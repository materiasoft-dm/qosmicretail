using Microsoft.AspNetCore.Components.Authorization;

namespace Mercurius.App.Core.Services
{
    // The signed-in user for the pages (AuthorizeView, [Authorize], user.Can(...)): the claims
    // AppSession keeps, so it works the same offline.
    public sealed class AppAuthenticationStateProvider : AuthenticationStateProvider, IDisposable
    {
        private readonly AppSession _session;

        public AppAuthenticationStateProvider(AppSession session)
        {
            _session = session;
            _session.Changed += OnChanged;
        }

        public override async Task<AuthenticationState> GetAuthenticationStateAsync()
        {
            await _session.LoadAsync();
            return new AuthenticationState(_session.User);
        }

        private void OnChanged() => NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(_session.User)));

        public void Dispose() => _session.Changed -= OnChanged;
    }
}
