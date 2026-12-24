using System.Net.Http.Json;
using Mercurius.Shared.Adjustments;
using Mercurius.Shared.Common;

namespace Mercurius.Client.Services
{
    public class StockChangesApiClient
    {
        private readonly HttpClient _http;
        public StockChangesApiClient(HttpClient http) => _http = http;

        public async Task<ProductStockDto> GetForProductAsync(int productId) =>
            await _http.GetFromJsonAsync<ProductStockDto>($"api/stock-changes/product/{productId}") ?? new();

        public async Task<ListResultDto<StockChangeDto>> GetAsync(bool waiting, int page, int pageSize) =>
            await _http.GetFromJsonAsync<ListResultDto<StockChangeDto>>($"api/stock-changes?waiting={(waiting ? "true" : "false")}&page={page}&pageSize={pageSize}") ?? new();

        /// <summary>Queued: there was no connection, so it is in the outbox and sent later.</summary>
        public async Task<(bool Queued, string? Error)> CreateAsync(CreateStockChangeRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/stock-changes", request);
            if (OfflineWriteHandler.WasQueued(response)) return (true, null);
            return (false, await ErrorOf(response));
        }

        public async Task<string?> ApproveAsync(int id) => await ErrorOf(await _http.PostAsync($"api/stock-changes/{id}/approve", null));

        public async Task<string?> DeclineAsync(int id, string? note) =>
            await ErrorOf(await _http.PostAsJsonAsync($"api/stock-changes/{id}/decline", new DeclineStockChangeRequest { Note = note }));

        public async Task<string?> WithdrawAsync(int id) => await ErrorOf(await _http.PostAsync($"api/stock-changes/{id}/withdraw", null));

        // Null when it went through, else the message to show.
        private static async Task<string?> ErrorOf(HttpResponseMessage response) =>
            response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The stock change wasn't saved.");
    }
}
