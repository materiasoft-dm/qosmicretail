using System.Net.Http.Headers;

namespace Mercurius.App.Core.Services
{
    // Signs every request the pages make with the device's token (the web sends its cookie instead).
    public sealed class BearerTokenHandler : DelegatingHandler
    {
        private readonly AppSession _session;

        public BearerTokenHandler(AppSession session) => _session = session;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await _session.LoadAsync();
            if (_session.Token != null && request.Headers.Authorization == null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _session.Token);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
