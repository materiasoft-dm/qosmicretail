using System.Diagnostics;
using System.Net.Http.Json;
using Mercurius.Client.Services;
using Mercurius.Shared.Admin;
using Microsoft.Extensions.Logging;

namespace Mercurius.App.Core.Services
{
    /// <summary>
    /// Over-the-air updates for the Windows app. It asks the server what the Install page offers
    /// (GET api/downloads, App.Version, published by app-build.yml with "[publish]") at start and every
    /// hour; when that's newer than this build the top bar offers it (AppUpdateNotice). Installing
    /// downloads /Downloads/App/Windows with the app's sign-in, starts the Inno Setup installer
    /// silently (/SILENT: no questions, a small progress window) and closes the app; the installer
    /// replaces the files and opens the app again ([Run] ... Check: WizardSilent in Mercurius.iss).
    /// The app's data (sign-in, unsent changes, saved data) is in %LOCALAPPDATA%\Mercurius, which the
    /// installer never touches, so nothing waiting to be sent is lost.
    /// </summary>
    public sealed class AppUpdater : IAppUpdates, IDisposable
    {
        public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);

        private readonly AppOptions _options;
        private readonly AppSession _session;
        private readonly SyncActivity _activity;
        private readonly ILogger<AppUpdater> _logger;
        private readonly HttpClient _http;
        private Timer? _timer;
        private int _installing;

        public AppUpdater(AppOptions options, AppSession session, SyncActivity activity, ILogger<AppUpdater> logger)
        {
            _options = options;
            _session = session;
            _activity = activity;
            _logger = logger;
            _http = new HttpClient(new BearerTokenHandler(session) { InnerHandler = new HttpClientHandler() })
            {
                BaseAddress = options.ServerBaseUrl,
                Timeout = TimeSpan.FromMinutes(15)
            };
            State = new AppUpdateState(options.Version, null, null, false, null);
        }

        public AppUpdateState State { get; private set; }
        public event Action? Changed;

        public void Start()
        {
            if (_timer != null) return;
            _session.Changed += () => { if (_session.Token != null) _ = CheckAsync(); };
            _timer = new Timer(_ => _ = CheckAsync(), null, TimeSpan.FromSeconds(20), CheckEvery);
        }

        public async Task CheckAsync()
        {
            if (_session.Token == null || _installing != 0) return;
            try
            {
                var info = await _http.GetFromJsonAsync<MobileAppDownloadsDto>("api/downloads");
                var published = info?.App.Windows.Available == true ? info.App.Version : null;
                var newer = IsNewer(published, _options.Version) ? published : null;
                if (newer != State.AvailableVersion)
                {
                    State = State with { AvailableVersion = newer, Error = null };
                    Changed?.Invoke();
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                // Offline or the server is busy: ask again next time.
            }
        }

        public static bool IsNewer(string? published, string current) =>
            Version.TryParse(published, out var p) && Version.TryParse(current, out var c) && p > c;

        public async Task InstallAsync()
        {
            if (State.AvailableVersion == null || Interlocked.Exchange(ref _installing, 1) != 0) return;
            var version = State.AvailableVersion;
            var busy = _activity.Begin($"Downloading Mercurius {version}");
            try
            {
                Set(State with { Progress = 0, Error = null });
                var path = Path.Combine(Path.GetTempPath(), $"Mercurius-Setup-{version}.exe");
                using (var response = await _http.GetAsync("Downloads/App/Windows", HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    var total = response.Content.Headers.ContentLength;
                    await using var source = await response.Content.ReadAsStreamAsync();
                    await using var file = File.Create(path);
                    var buffer = new byte[81920];
                    long read = 0;
                    int n;
                    var lastShown = -1;
                    while ((n = await source.ReadAsync(buffer)) > 0)
                    {
                        await file.WriteAsync(buffer.AsMemory(0, n));
                        read += n;
                        var percent = total > 0 ? (int)(read * 100 / total.Value) : 0;
                        if (percent != lastShown)
                        {
                            lastShown = percent;
                            Set(State with { Progress = percent });
                        }
                    }
                    if (total.HasValue && read != total.Value) throw new IOException("The download was cut off.");
                }

                // A Windows program starts with "MZ"; anything else (an error page) is not run.
                await using (var check = File.OpenRead(path))
                {
                    if (check.Length < 1_000_000 || check.ReadByte() != 'M' || check.ReadByte() != 'Z')
                        throw new IOException("The downloaded file isn't the Mercurius installer.");
                }

                Set(State with { Progress = null, Installing = true });
                Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS")
                {
                    UseShellExecute = true
                });
                await Task.Delay(1500);   // let the installer window appear before this one goes
                (_options.QuitForUpdate ?? (() => Environment.Exit(0)))();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "App update to {Version} failed", version);
                Interlocked.Exchange(ref _installing, 0);
                Set(State with
                {
                    Progress = null,
                    Installing = false,
                    Error = ex is HttpRequestException or TaskCanceledException
                        ? "Couldn't download the update. Check the connection and try again."
                        : $"Couldn't install the update: {ex.Message}"
                });
            }
            finally
            {
                busy.Dispose();
            }
        }

        private void Set(AppUpdateState state)
        {
            State = state;
            Changed?.Invoke();
        }

        public void Dispose()
        {
            _timer?.Dispose();
            _http.Dispose();
        }
    }
}
