using Microsoft.AspNetCore.Components;

namespace Mercurius.Client.Services
{
    public sealed record CapturedPhoto(byte[] Content, string FileName, string ContentType);

    /// <summary>
    /// What differs between the two places the UI runs: the web app (Blazor WebAssembly in a browser,
    /// signed in with the server's cookie, served from the same site as the API) and the installable
    /// app (Mercurius.App: .NET MAUI Blazor Hybrid, signed in with a bearer token, its pages bundled
    /// inside the app and the API on the live server). The web registers <see cref="WebAppHost"/>;
    /// the app registers its own.
    /// </summary>
    public interface IAppHost
    {
        /// <summary>True in the installable app.</summary>
        bool IsNativeApp { get; }

        /// <summary>Opens the device camera in the installed app; web clients use a file input instead.</summary>
        Task<CapturedPhoto?> CaptureReceiptPhotoAsync();

        /// <summary>
        /// An address the browser itself loads from the server (an image, a download): unchanged on
        /// the web, where the pages and the server share one site; the full server address in the app.
        /// </summary>
        string ServerUrl(string path);

        /// <summary>
        /// What an &lt;img&gt; should load for an image on the server (a product photo, a QR code).
        /// The web uses the address as is (the browser sends the sign-in cookie). The app fetches it
        /// through its signed-in, offline-saving HttpClient and returns a data: URL, because an
        /// &lt;img&gt; there can't send the bearer token and would have nothing to show offline.
        /// </summary>
        Task<string?> ImageSourceAsync(string? serverPath);

        /// <summary>Takes a signed-out person to the sign-in page, coming back to <paramref name="returnUrl"/> afterwards.</summary>
        void GoToSignIn(string returnUrl);

        /// <summary>Signs out (the app only: the web posts the sign-out form, which clears the cookie on the server).</summary>
        Task SignOutAsync();

        /// <summary>
        /// After the person changed their own password: the server has already reissued the web's
        /// cookie, but the app's token carried the old security stamp and is no longer accepted, so
        /// the app signs in again with the new password. Returns what to tell them if that failed.
        /// </summary>
        Task<string?> RenewSignInAsync(string email, string newPassword);
    }

    public sealed class WebAppHost : IAppHost
    {
        private readonly NavigationManager _navigation;

        public WebAppHost(NavigationManager navigation) => _navigation = navigation;

        public bool IsNativeApp => false;

        public Task<CapturedPhoto?> CaptureReceiptPhotoAsync() => Task.FromResult<CapturedPhoto?>(null);

        public string ServerUrl(string path) => path;

        public Task<string?> ImageSourceAsync(string? serverPath) => Task.FromResult(serverPath);

        public void GoToSignIn(string returnUrl) =>
            _navigation.NavigateTo($"account/login?ReturnUrl={Uri.EscapeDataString(returnUrl)}", forceLoad: true);

        public Task SignOutAsync()
        {
            _navigation.NavigateTo("account/login", forceLoad: true);
            return Task.CompletedTask;
        }

        public Task<string?> RenewSignInAsync(string email, string newPassword) => Task.FromResult<string?>(null);
    }
}
