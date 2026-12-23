using System.Net.Http.Json;
using Mercurius.Shared.Suppliers;

namespace Mercurius.Client.Services
{
    public class SuppliersApiClient
    {
        private readonly HttpClient _http;

        public SuppliersApiClient(HttpClient http)
        {
            _http = http;
        }

        public async Task<SupplierListResultDto> GetAsync(string? search, int page, int pageSize, CancellationToken ct = default)
        {
            var url = $"api/suppliers?search={Uri.EscapeDataString(search ?? string.Empty)}&page={page}&pageSize={pageSize}";
            var result = await _http.GetFromJsonAsync<SupplierListResultDto>(url, ct);
            return result ?? new SupplierListResultDto();
        }

        /// <returns>What went wrong, or null when saved (or queued, offline).</returns>
        public async Task<string?> CreateAsync(CreateSupplierRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/suppliers", request);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The supplier couldn't be added.");
        }

        public async Task<string?> UpdateAsync(int id, UpdateSupplierRequest request)
        {
            var response = await _http.PutAsJsonAsync($"api/suppliers/{id}", request);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The supplier couldn't be saved.");
        }
    }
}
