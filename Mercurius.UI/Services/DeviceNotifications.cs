using System.Net.Http.Json;
using System.Security.Claims;
using Mercurius.Shared.Notifications;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// Notifications on this phone or browser (Web Push): a message appears although Mercurius isn't open. Turned on per device, by the person who
    /// uses it (Account settings). The browser gives the device an address; the server keeps it and sends there (Mercurius/Services/Notifications).
    /// Online only. The installed Windows and Android apps can't show them.
    /// </summary>
    public sealed class DeviceNotifications
    {
        public const string On = "on", Off = "off", Blocked = "blocked", NeedsHomeScreen = "home-screen", Unsupported = "unsupported";

        private readonly HttpClient _http;
        private readonly IJSRuntime _js;
        private readonly IAppHost _host;
        private readonly AuthenticationStateProvider _auth;
        private string? _serverKey;

        public DeviceNotifications(HttpClient http, IJSRuntime js, IAppHost host, AuthenticationStateProvider auth)
        {
            _http = http;
            _js = js;
            _host = host;
            _auth = auth;
        }

        private async Task<string> UserIdAsync() => (await _auth.GetAuthenticationStateAsync()).User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "";

        /// <summary>Whether they are on for this person, and if not, why. Also gets ready for <see cref="TurnOnAsync"/>, which can't wait for the server.</summary>
        public async Task<string> GetStateAsync()
        {
            var state = _host.IsNativeApp ? Unsupported : await _js.InvokeAsync<string>("mercuriusNotifications.state", await UserIdAsync());
            if (state == Off) _serverKey ??= await GetServerKeyAsync();
            return state;
        }

        /// <summary>Call it straight from the tap: the browser asks its question only right after one.</summary>
        /// <returns>What went wrong, if anything did. Someone who answered "no" has just been asked, so that isn't an error.</returns>
        public async Task<string?> TurnOnAsync()
        {
            NotificationDeviceRequest? device;
            try
            {
                device = await _js.InvokeAsync<NotificationDeviceRequest?>("mercuriusNotifications.turnOn", _serverKey, await UserIdAsync());
            }
            catch (JSException)
            {
                return "This browser couldn't turn notifications on. Check the connection and try again.";
            }
            if (device == null) return null;
            var error = await RegisterAsync(device);
            if (error != null) await _js.InvokeVoidAsync("mercuriusNotifications.turnOff");
            return error;
        }

        public async Task TurnOffAsync()
        {
            var device = await _js.InvokeAsync<NotificationDeviceRequest?>("mercuriusNotifications.current");
            await _js.InvokeVoidAsync("mercuriusNotifications.turnOff");
            if (device != null) await _http.PostAsJsonAsync("api/notifications/devices/off", device);
        }

        public async Task<string?> TestAsync()
        {
            var device = await _js.InvokeAsync<NotificationDeviceRequest?>("mercuriusNotifications.current") ?? new NotificationDeviceRequest();
            var response = await _http.PostAsJsonAsync("api/notifications/devices/test", device);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The test couldn't be sent.");
        }

        /// <summary>
        /// When Mercurius opens: a browser changes a device's address now and then, and the server forgets a device after a new password, so tell it
        /// again. When someone else had turned them on here, turn them off: theirs would appear on this person's phone.
        /// </summary>
        public async Task StartAsync()
        {
            if (_host.IsNativeApp) return;
            try
            {
                if (await _js.InvokeAsync<string?>("mercuriusNotifications.owner") is not { } owner) return;
                if (owner != await UserIdAsync()) await _js.InvokeVoidAsync("mercuriusNotifications.turnOff");
                else if (await GetServerKeyAsync() is { } key) await RegisterAsync(await _js.InvokeAsync<NotificationDeviceRequest>("mercuriusNotifications.subscribe", key));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JSException)
            {
                // Next time.
            }
        }

        private async Task<string?> RegisterAsync(NotificationDeviceRequest device)
        {
            var response = await _http.PostAsJsonAsync("api/notifications/devices", device);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "Notifications couldn't be turned on. Try again.");
        }

        private async Task<string?> GetServerKeyAsync()
        {
            var response = await _http.GetAsync("api/notifications/key");
            return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync<NotificationKeyDto>())?.PublicKey : null;
        }
    }
}
