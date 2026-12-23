using System.Net.Http.Json;
using Mercurius.Shared.MedicineBatches;

namespace Mercurius.Client.Services
{
    public class MedicineBatchesApiClient
    {
        private readonly HttpClient _http;
        public MedicineBatchesApiClient(HttpClient http) => _http = http;

        /// <returns>Null when there is no such product.</returns>
        public async Task<MedicineBatchListResultDto?> GetAsync(int productId)
        {
            var response = await _http.GetAsync($"api/medicine-batches?productId={productId}");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<MedicineBatchListResultDto>();
        }

        public async Task<(bool Success, string? Error)> CreateAsync(CreateMedicineBatchRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/medicine-batches", request);
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "The stock couldn't be added."));
        }

        public async Task DeleteAsync(int id) => await _http.DeleteAsync($"api/medicine-batches/{id}");
    }
}
