using System.Security.Claims;
using System.Threading.Channels;
using Mercurius.Common.Constants;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Mercurius.Services.Logging
{
    /// <summary>"Logs" in appsettings.json.</summary>
    public sealed class LogSettings
    {
        /// <summary>One of <see cref="LogStores.All"/>.</summary>
        public string Store { get; set; } = LogStores.File;
        public int KeepDays { get; set; } = 30;

        /// <summary>For the files and for the SQLite file. Empty: "logs" next to the app.</summary>
        public string? Folder { get; set; }
    }

    public static class LogStores
    {
        public const string File = "File", Database = "Database", Sqlite = "Sqlite";
        public static readonly string[] All = { File, Database, Sqlite };

        /// <param name="mercuriusDatabase">Connects to the database Mercurius itself uses.</param>
        public static ILogStore Create(string store, string folder, Action<DbContextOptionsBuilder> mercuriusDatabase)
        {
            if (Is(Database)) return new DatabaseLogStore("the database", mercuriusDatabase);
            if (Is(Sqlite))
            {
                Directory.CreateDirectory(folder);
                return new DatabaseLogStore("a SQLite file on the server", options => options.UseSqlite($"Data Source={Path.Combine(folder, "log.sqlite")}"));
            }
            return new FileLogStore(folder);

            bool Is(string name) => string.Equals(store, name, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Everything Mercurius writes to an ILogger ends up here and is saved by the chosen <see cref="ILogStore"/>, in the background and
    /// together with what came at the same time, so nobody waits for the log. When the store can't be reached (the database is down,
    /// which is when the log matters most) entries go to the files instead.
    /// </summary>
    [ProviderAlias("Mercurius")]
    public sealed class AppLog : ILoggerProvider
    {
        private const int MaxWaiting = 10_000, MaxAtOnce = 500, MaxMessage = 4_000, MaxDetails = 20_000;

        private readonly ILogStore _store;
        private readonly FileLogStore _files;
        private readonly TimeSpan _keep;
        private readonly IHttpContextAccessor _http;
        private readonly Channel<LogEntry> _waiting;
        private readonly CancellationTokenSource _closing = new();
        private readonly Task _writing;
        private int _lost;
        private DateTime _oldDeletedUtc;

        public AppLog(ILogStore store, IOptions<LogSettings> settings, IWebHostEnvironment host, IHttpContextAccessor http)
        {
            _store = store;
            _files = store as FileLogStore ?? new FileLogStore(FolderOf(settings.Value, host));
            _keep = TimeSpan.FromDays(Math.Max(1, settings.Value.KeepDays));
            _http = http;
            _waiting = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(MaxWaiting) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true },
                _ => Interlocked.Increment(ref _lost));
            _writing = Task.Run(WriteAsync);
        }

        public static string FolderOf(LogSettings settings, IWebHostEnvironment host) =>
            string.IsNullOrWhiteSpace(settings.Folder) ? Path.Combine(host.ContentRootPath, "logs") : settings.Folder;

        public ILogger CreateLogger(string category) =>
            new Logger(this, category.StartsWith("Mercurius.", StringComparison.Ordinal) ? category[(category.LastIndexOf('.') + 1)..] : category);

        /// <param name="request">Null: the request being answered.</param>
        public void Add(LogLevel level, string source, string message, string? details = null, string? request = null)
        {
            var http = _http.HttpContext;
            _waiting.Writer.TryWrite(new LogEntry
            {
                TimeUtc = DateTime.UtcNow,
                Level = level,
                Source = Clip(source, 200)!,
                Message = Clip(message, MaxMessage)!,
                Details = Clip(details, MaxDetails),
                UserName = Clip(http?.User.Identity?.Name, 256),
                TenantId = int.TryParse(http?.User.FindFirstValue(MercuriusClaimTypes.TenantId), out var tenant) ? tenant : null,
                Request = Clip(request ?? (http == null ? null : $"{http.Request.Method} {http.Request.Path}"), 300),
                RequestId = Clip(http?.TraceIdentifier, 100)
            });
        }

        private async Task WriteAsync()
        {
            while (await _waiting.Reader.WaitToReadAsync())
            {
                var entries = new List<LogEntry>();
                while (entries.Count < MaxAtOnce && _waiting.Reader.TryRead(out var entry)) entries.Add(entry);
                if (Interlocked.Exchange(ref _lost, 0) is > 0 and var lost) entries.Add(Note($"{lost} log entries were dropped: they came faster than they could be saved."));
                Save(entries);
                DeleteOld();
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), _closing.Token);
                }
                catch (OperationCanceledException)
                {
                    // Closing: save what is left without pausing.
                }
            }
        }

        private void Save(List<LogEntry> entries)
        {
            try
            {
                _store.Write(entries);
                return;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"The log couldn't be saved in {_store.Place}: {ex}");
                if (_store == _files) return;
                entries.Add(Note($"These entries are here because the log couldn't be saved in {_store.Place}.", ex));
            }
            try
            {
                foreach (var entry in entries) entry.Id = 0;
                _files.Write(entries);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Nor in {_files.Place}: {ex}");
            }
        }

        private void DeleteOld()
        {
            var now = DateTime.UtcNow;
            if (now - _oldDeletedUtc < TimeSpan.FromHours(12)) return;
            _oldDeletedUtc = now;
            try
            {
                _store.Delete(now - _keep);
                if (_store != _files) _files.Delete(now - _keep); // from before the store was changed
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Old log entries couldn't be deleted: {ex}");
            }
        }

        private static LogEntry Note(string message, Exception? exception = null) =>
            new() { TimeUtc = DateTime.UtcNow, Level = LogLevel.Warning, Source = nameof(AppLog), Message = message, Details = Clip(exception?.ToString(), MaxDetails) };

        private static string? Clip(string? text, int length) => text == null || text.Length <= length ? text : text[..(length - 1)] + "…";

        /// <summary>Saves what is waiting. Also called when Mercurius is about to stop because of an error, which is worth reading afterwards.</summary>
        public void Dispose()
        {
            if (!_waiting.Writer.TryComplete()) return;
            _closing.Cancel();
            _writing.Wait(TimeSpan.FromSeconds(5));
        }

        private sealed class Logger(AppLog log, string source) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel level) => level != LogLevel.None;

            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
            {
                // Someone left the page while it was loading: the framework calls the query it had to stop an error.
                if (log._http.HttpContext?.RequestAborted.IsCancellationRequested == true && source.StartsWith("Microsoft.", StringComparison.Ordinal)) return;
                log.Add(level, source, format(state, exception), exception?.ToString());
            }
        }
    }

    public static class AppLogServices
    {
        /// <param name="mercuriusDatabase">Connects to the database Mercurius itself uses.</param>
        public static void AddAppLog(this WebApplicationBuilder builder, Action<DbContextOptionsBuilder> mercuriusDatabase)
        {
            var section = builder.Configuration.GetSection("Logs");
            builder.Services.Configure<LogSettings>(section);
            var settings = section.Get<LogSettings>() ?? new LogSettings();
            builder.Services.AddSingleton(_ => LogStores.Create(settings.Store, AppLog.FolderOf(settings, builder.Environment), mercuriusDatabase));
            builder.Services.AddSingleton<AppLog>();
            builder.Services.AddSingleton<ILoggerProvider>(services => services.GetRequiredService<AppLog>());
        }

        /// <summary>What no request reports: starting, and errors that stop Mercurius (a database update that fails, for one).</summary>
        public static void LogStartsAndCrashes(this WebApplication app)
        {
            var settings = app.Services.GetRequiredService<IOptions<LogSettings>>().Value;
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(AppLog).Assembly.Location).ProductVersion;
            app.Logger.LogInformation("Mercurius {Version} is starting. The log is kept in {Place} for {Days} days",
                version, app.Services.GetRequiredService<ILogStore>().Place, settings.KeepDays);
            if (!LogStores.All.Contains(settings.Store, StringComparer.OrdinalIgnoreCase))
                app.Logger.LogWarning("Logs:Store is \"{Store}\", which isn't one of {Stores}: using files", settings.Store, string.Join(", ", LogStores.All));

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                app.Logger.LogCritical(e.ExceptionObject as Exception, "Mercurius stopped because of an error");
                app.Services.GetRequiredService<AppLog>().Dispose();
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                // A sign-in page that redirects ends with one of these, and so does work that was cancelled.
                if (e.Exception.Flatten().InnerExceptions.All(x => x is NavigationException or OperationCanceledException)) return;
                app.Logger.LogError(e.Exception, "Something in the background failed unnoticed");
            };
        }
    }
}
