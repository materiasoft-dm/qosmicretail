using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Mercurius.Shared.Admin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// Catches the errors of the pages on this device (Blazor writes them to its logger). A logger only where the pages run on the
    /// device: Mercurius.Client's Program.cs and AddMercuriusApp. <see cref="DeviceErrorReporter"/> sends them to the server's log.
    /// </summary>
    public sealed class DeviceErrors : ILoggerProvider, ILogger
    {
        // Until the page is opened again: one that breaks over and over says the same thing.
        private const int MaxReported = 20;

        private readonly ConcurrentQueue<DeviceErrorDto> _new = new();
        private int _reported;

        public event Action? Added;

        public void Add(string message, string? details)
        {
            if (Interlocked.Increment(ref _reported) > MaxReported) return;
            _new.Enqueue(new DeviceErrorDto { TimeUtc = DateTime.UtcNow, Message = message, Details = details });
            Added?.Invoke();
        }

        public bool TryTake(out DeviceErrorDto? error) => _new.TryDequeue(out error);

        public ILogger CreateLogger(string category) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => level is LogLevel.Error or LogLevel.Critical;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            // Only no connection: the page says so, and it isn't an error of ours.
            if (!IsEnabled(level) || exception is HttpRequestException { StatusCode: null } or OperationCanceledException) return;
            Add(exception?.Message ?? format(state, exception), exception?.ToString());
        }

        public void Dispose() { }
    }

    /// <summary>
    /// Sends this device's errors to the server's log (Settings → Logs), script errors included. An error is saved on the device first and
    /// stays there until the server has it: people reload a page that broke at once, and it may have broken without a connection.
    /// </summary>
    public sealed class DeviceErrorReporter : IDisposable
    {
        private const string Key = "mercurius.errors";
        private const int MaxKept = 50;

        private readonly DeviceErrors _errors;
        private readonly SyncService _sync;
        private readonly HttpClient _http;
        private readonly IJSRuntime _js;
        private readonly IAppHost _host;
        private readonly NavigationManager _navigation;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private DotNetObjectReference<DeviceErrorReporter>? _self;
        private List<DeviceErrorDto> _kept = new();
        private string _device = "";

        public DeviceErrorReporter(DeviceErrors errors, SyncService sync, HttpClient http, IJSRuntime js, IAppHost host, NavigationManager navigation)
        {
            _errors = errors;
            _sync = sync;
            _http = http;
            _js = js;
            _host = host;
            _navigation = navigation;
        }

        public async Task StartAsync()
        {
            try
            {
                _self = DotNetObjectReference.Create(this);
                var version = typeof(DeviceErrors).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                _device = $"version {version}, {await _js.InvokeAsync<string>("mercuriusErrors.watch", _self)}";
                if (await _js.InvokeAsync<string?>("localStorage.getItem", Key) is { Length: > 0 } saved)
                    _kept = JsonSerializer.Deserialize<List<DeviceErrorDto>>(saved) ?? new();
            }
            catch (Exception ex) when (ex is JSException or JsonException)
            {
                // No storage in this browser: errors are still sent while there is a connection.
            }
            _errors.Added += Send;
            _sync.Changed += Send;
            Send();
        }

        [JSInvokable]
        public void OnScriptError(string message, string? details) => _errors.Add(message, details);

        private void Send() => _ = SendAsync();

        private async Task SendAsync()
        {
            if (!await _gate.WaitAsync(0)) return;
            try
            {
                var added = false;
                while (_errors.TryTake(out var error))
                {
                    error!.InApp = _host.IsNativeApp;
                    error.Device = _device;
                    error.Page = new Uri(_navigation.Uri).AbsolutePath;
                    if (_kept.Count < MaxKept) _kept.Add(error);
                    added = true;
                }
                if (added) await KeepAsync();
                if (_kept.Count == 0 || _sync.Status.IsOffline) return;

                var sending = _kept.Take(DeviceErrorDto.MaxAtOnce).ToList();
                using var request = new HttpRequestMessage(HttpMethod.Post, "api/device-log") { Content = JsonContent.Create(sending) };
                request.Options.Set(ApiRequestOptions.Suppress401Redirect, true);
                request.Options.Set(OfflineWriteHandler.Bypass, true); // it isn't a change of the person's, for the outbox
                using var response = await _http.SendAsync(request);
                if (!response.IsSuccessStatusCode) return;
                _kept.RemoveRange(0, sending.Count);
                await KeepAsync();
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JSException or JSDisconnectedException)
            {
                Debug.WriteLine(ex); // the next check of the connection tries again
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task KeepAsync()
        {
            if (_kept.Count == 0) await _js.InvokeVoidAsync("localStorage.removeItem", Key);
            else await _js.InvokeVoidAsync("localStorage.setItem", Key, JsonSerializer.Serialize(_kept));
        }

        public void Dispose()
        {
            _errors.Added -= Send;
            _sync.Changed -= Send;
            _self?.Dispose();
        }
    }
}
