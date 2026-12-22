using System.Net.Http.Json;
using Mercurius.Shared.GCash;

namespace Mercurius.Client.Services
{
    public class GCashApiClient
    {
        private const string NeedsConnection = "This needs a connection. Try again when you're back online.";

        private readonly HttpClient _http;
        public GCashApiClient(HttpClient http) => _http = http;

        private static int Offset => (int)DateTimeOffset.Now.Offset.TotalMinutes;

        public async Task<GCashPageDto> GetAsync(DateTime day) =>
            await _http.GetFromJsonAsync<GCashPageDto>($"api/gcash?date={day:yyyy-MM-dd}&utcOffsetMinutes={Offset}") ?? new();

        public async Task<List<GCashMovementDto>> GetDepositsAsync(DateTime month) =>
            await _http.GetFromJsonAsync<List<GCashMovementDto>>($"api/gcash/deposits?month={month:yyyy-MM}-01&utcOffsetMinutes={Offset}") ?? new();

        /// <summary>Queued = true when there was no connection: it is in the outbox and sent later, recorded once.</summary>
        public async Task<(bool Queued, string? Error)> AddEntryAsync(SaveGCashEntryRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/gcash/entries", request);
            if (OfflineWriteHandler.WasQueued(response)) return (true, null);
            return (false, response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "It couldn't be saved."));
        }

        // Online only from here. Null when it worked, else what to show.
        public Task<string?> RemoveEntryAsync(int id) =>
            SendAsync(() => _http.DeleteAsync($"api/gcash/entries/{id}"), "It couldn't be cancelled.");

        public Task<string?> SaveFeesAsync(List<GCashFeeBracketDto> brackets) =>
            SendAsync(() => _http.PutAsJsonAsync("api/gcash/fees", new SaveGCashFeesRequest { Brackets = brackets }), "The fees couldn't be saved.");

        public Task<string?> StartLoyverseSyncAsync() =>
            SendAsync(() => _http.PostAsJsonAsync("api/gcash/loyverse-sync", new StartGCashSyncRequest { UtcOffsetMinutes = Offset }), "The sync couldn't start.");

        private static async Task<string?> SendAsync(Func<Task<HttpResponseMessage>> send, string fallback)
        {
            try
            {
                var response = await send();
                return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, fallback);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return NeedsConnection;
            }
        }
    }
}
