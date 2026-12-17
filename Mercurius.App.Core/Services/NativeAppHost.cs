using Mercurius.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Mercurius.App.Core.Services
{
    // IAppHost for the installable app: pages are inside the app, the API is on the server, and
    // signing in happens on the app's own sign-in page (Pages/AppLogin.razor).
    public sealed class NativeAppHost : IAppHost
    {
        private readonly NavigationManager _navigation;
        private readonly AppSession _session;
        private readonly AppOptions _options;
        private readonly IServiceProvider _services;

        public NativeAppHost(NavigationManager navigation, AppSession session, AppOptions options, IServiceProvider services)
        {
            _navigation = navigation;
            _session = session;
            _options = options;
            _services = services;
        }

        public bool IsNativeApp => true;

        public Task<CapturedPhoto?> CaptureReceiptPhotoAsync() =>
            _options.CaptureReceiptPhotoAsync?.Invoke() ?? Task.FromResult<CapturedPhoto?>(null);

        public string ServerUrl(string path) => new Uri(_options.ServerBaseUrl, path.TrimStart('/')).ToString();

        public async Task<string?> ImageSourceAsync(string? serverPath)
        {
            if (string.IsNullOrEmpty(serverPath)) return null;
            if (serverPath.StartsWith("data:", StringComparison.Ordinal)) return serverPath;
            try
            {
                // The pages' HttpClient: signed in, and its answer is saved for offline.
                var http = _services.GetRequiredService<HttpClient>();
                using var response = await http.GetAsync(serverPath.TrimStart('/'));
                if (!response.IsSuccessStatusCode) return null;
                var type = response.Content.Headers.ContentType?.MediaType ?? "image/png";
                var bytes = await response.Content.ReadAsByteArrayAsync();
                return $"data:{type};base64,{Convert.ToBase64String(bytes)}";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return null;   // offline and never saved: no picture
            }
        }

        public void GoToSignIn(string returnUrl)
        {
            if (_navigation.ToBaseRelativePath(_navigation.Uri).StartsWith("account/login", StringComparison.OrdinalIgnoreCase)) return;
            _navigation.NavigateTo($"account/login?ReturnUrl={Uri.EscapeDataString(returnUrl)}");
        }

        public Task<string?> RenewSignInAsync(string email, string newPassword) =>
            _session.SignInAsync(email, newPassword);

        public async Task SignOutAsync()
        {
            await _session.SignOutAsync();
            _navigation.NavigateTo("account/login");
        }
    }
}
