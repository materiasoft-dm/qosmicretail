using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Mercurius.Repo.Models;
using Mercurius.Shared.Notifications;

namespace Mercurius.Services.Notifications
{
    /// <summary>Hands a notification to the push service of a device's maker (Apple, Google, Mozilla or Microsoft), which delivers it, now or when the device is on again.</summary>
    public sealed class PushClient
    {
        public enum Result
        {
            Delivered,
            /// <summary>Notifications were turned off there, or Mercurius was removed from it. It won't come back under this address.</summary>
            DeviceGone,
            Failed
        }

        private const int MaxTextLength = 300;
        private static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);
        // Apple turns away senders that make a new token for every notification; one may be valid for a day at most.
        private static readonly TimeSpan TokenLasts = TimeSpan.FromHours(12);
        private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(3);

        private readonly IHttpClientFactory _http;
        private readonly PushKey _key;
        private readonly ILogger<PushClient> _logger;
        private readonly string? _testService;
        private readonly ConcurrentDictionary<(string Service, string Site), (string Header, DateTimeOffset Until)> _tokens = new();

        public PushClient(IHttpClientFactory http, PushKey key, IConfiguration config, ILogger<PushClient> logger)
        {
            _http = http;
            _key = key;
            _logger = logger;
            _testService = config["Notifications:TestService"];
        }

        /// <summary>Only the push services of the browsers there are: the server never calls an address just because a browser sent it.</summary>
        public bool IsPushService(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return false;
            if (_testService != null && uri.GetLeftPart(UriPartial.Authority) == _testService) return true;
            return uri is { Scheme: "https", IsDefaultPort: true } && (uri.Host == "fcm.googleapis.com"
                || new[] { ".push.apple.com", ".push.services.mozilla.com", ".notify.windows.com" }.Any(uri.Host.EndsWith));
        }

        public async Task<Result> SendAsync(NotificationDevice device, NotificationDto notification, CancellationToken ct)
        {
            // Declarative Web Push, which iPhones show by themselves; anywhere else the service worker shows it. Both open "navigate".
            var message = JsonSerializer.SerializeToUtf8Bytes(new
            {
                web_push = 8030,
                notification = new { title = notification.Title, body = Shorten(notification.Text), navigate = $"{device.Site}/{notification.Link}", lang = "en" }
            });
            var service = new Uri(device.Endpoint);
            try
            {
                var body = WebPush.Encrypt(message, Base64Url.DecodeFromChars(device.PublicKey), Base64Url.DecodeFromChars(device.Secret));
                var response = await SendAsync(device, service, body, ct);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
                {
                    response.Dispose();
                    await Task.Delay(RetryAfter, ct);
                    response = await SendAsync(device, service, body, ct);
                }
                using (response)
                {
                    if (response.IsSuccessStatusCode) return Result.Delivered;
                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return Result.DeviceGone;
                    var reason = await response.Content.ReadAsStringAsync(ct);
                    _logger.LogWarning("{Service} refused a notification: {Status} {Reason}", service.Host, (int)response.StatusCode, reason.Length > 200 ? reason[..200] : reason);
                    return Result.Failed;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "{Service} could not be reached to deliver a notification", service.Host);
                return Result.Failed;
            }
        }

        private async Task<HttpResponseMessage> SendAsync(NotificationDevice device, Uri service, byte[] body, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, service) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentEncoding.Add("aes128gcm");
            request.Headers.TryAddWithoutValidation("Authorization", await TokenAsync(service.GetLeftPart(UriPartial.Authority), device.Site, ct));
            request.Headers.Add("TTL", ((int)KeptFor.TotalSeconds).ToString());
            request.Headers.Add("Urgency", "high");
            // Of those a device missed while it was off, it gets only the last: each says everything that waits.
            request.Headers.Add("Topic", "mercurius");
            return await _http.CreateClient(nameof(PushClient)).SendAsync(request, ct);
        }

        private async Task<string> TokenAsync(string service, string site, CancellationToken ct)
        {
            var now = DateTimeOffset.UtcNow;
            if (_tokens.TryGetValue((service, site), out var token) && token.Until > now) return token.Header;
            var header = WebPush.Authorization(service, site, await _key.GetAsync(ct), now + TokenLasts);
            _tokens[(service, site)] = (header, now + TokenLasts / 2);
            return header;
        }

        private static string Shorten(string text) => text.Length <= MaxTextLength ? text : text[..(MaxTextLength - 1)] + "…";
    }
}
