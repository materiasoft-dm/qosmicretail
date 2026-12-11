using System.Net.Http.Json;
using Mercurius.Shared.Reports;

namespace Mercurius.Client.Services
{
    public class ReportsApiClient
    {
        private readonly HttpClient _http;
        public ReportsApiClient(HttpClient http) => _http = http;

        public async Task<SupplierPriceReportDto> GetSupplierPricesAsync(int months) =>
            await _http.GetFromJsonAsync<SupplierPriceReportDto>($"api/reports/supplier-prices?months={months}") ?? new();
    }
}
