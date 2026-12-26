using System.Net.Http.Json;
using Mercurius.Shared.Adjustments;

namespace Mercurius.Client.Services
{
    public class StockCountApiClient
    {
        private readonly HttpClient _http;
        public StockCountApiClient(HttpClient http) => _http = http;

        // filter: uncounted | counted | mismatch | all (see StockCountApiController.Get).
        public async Task<StockCountPageDto> GetAsync(string period, string? search, string filter, int page, int pageSize, CancellationToken ct = default)
        {
            var url = $"api/stock-count?period={Uri.EscapeDataString(period)}&search={Uri.EscapeDataString(search ?? string.Empty)}"
                + $"&filter={Uri.EscapeDataString(filter)}&page={page}&pageSize={pageSize}";
            return await _http.GetFromJsonAsync<StockCountPageDto>(url, ct) ?? new();
        }

        // By a scanned code (ScanListener), counted or not.
        public async Task<List<StockCountItemDto>> FindAsync(string period, string code) =>
            (await _http.GetFreshAsync<StockCountPageDto>($"api/stock-count?period={Uri.EscapeDataString(period)}&filter=all&code={Uri.EscapeDataString(code)}")).Items;

        public async Task<List<StockCountMonthDto>> GetMonthsAsync(CancellationToken ct = default) =>
            await _http.GetFromJsonAsync<List<StockCountMonthDto>>("api/stock-count/months", ct) ?? new();

        /// <summary>
        /// Queued = true when there was no connection: the count is in the outbox and is sent later
        /// (it sets the item's count, so sending it twice changes nothing).
        /// </summary>
        public async Task<(StockCountLineDto? Line, bool Queued, string? Error)> SaveLineAsync(string period, SaveStockCountRequest request)
        {
            var response = await _http.PostAsJsonAsync($"api/stock-count/{period}/lines", request);
            if (OfflineWriteHandler.WasQueued(response)) return (null, true, null);
            if (!response.IsSuccessStatusCode) return (null, false, await ApiErrors.ReadAsync(response, "The count wasn't saved."));
            return (await response.Content.ReadFromJsonAsync<StockCountLineDto>(), false, null);
        }

        public async Task<(bool Queued, string? Error)> RemoveLineAsync(string period, int productId)
        {
            var response = await _http.DeleteAsync($"api/stock-count/{period}/lines/{productId}");
            if (OfflineWriteHandler.WasQueued(response)) return (true, null);
            return response.IsSuccessStatusCode ? (false, null) : (false, await ApiErrors.ReadAsync(response, "The count wasn't removed."));
        }

        public Task<string?> SubmitAsync(string period) => PostAsync($"api/stock-count/{period}/submit", null, "Couldn't submit the count.");

        public Task<string?> ApproveAsync(string period, string? note) =>
            PostAsync($"api/stock-count/{period}/approve", new StockCountReviewRequest { Note = note }, "Couldn't approve the count.");

        public Task<string?> ReturnAsync(string period, string? note) =>
            PostAsync($"api/stock-count/{period}/return", new StockCountReviewRequest { Note = note }, "Couldn't send the count back.");

        // Null on success, else the message to show.
        private async Task<string?> PostAsync(string url, object? body, string fallback)
        {
            var response = body == null ? await _http.PostAsync(url, null) : await _http.PostAsJsonAsync(url, body);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, fallback);
        }
    }
}
