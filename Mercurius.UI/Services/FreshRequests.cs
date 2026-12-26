using System.Net.Http.Json;

namespace Mercurius.Client.Services
{
    public static class FreshRequests
    {
        /// <summary>
        /// Reads something that is only useful as it is now: never the copy saved on this device (the service worker's, or the app's), and
        /// without waiting more than 6 seconds for a connection that is there but doesn't work.
        /// </summary>
        public static async Task<T> GetFreshAsync<T>(this HttpClient http, string url) where T : new()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("X-Mercurius-Offline-Fallback", "none");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var response = await http.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(timeout.Token) ?? new T();
        }
    }
}
