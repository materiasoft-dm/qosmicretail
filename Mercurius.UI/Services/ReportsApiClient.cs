using System.Net.Http.Json;
using Mercurius.Shared.Products;
using Mercurius.Shared.Reports;

namespace Mercurius.Client.Services
{
    public class ReportsApiClient
    {
        private readonly HttpClient _http;
        public ReportsApiClient(HttpClient http) => _http = http;

        public async Task<SupplierPriceReportDto> GetSupplierPricesAsync(int months) =>
            await _http.GetFromJsonAsync<SupplierPriceReportDto>($"api/reports/supplier-prices?months={months}") ?? new();

        // from/to: local calendar days, both inclusive; the server turns them into UTC with this device's offset.
        private static string Range(DateTime? from, DateTime? to)
        {
            var url = "";
            if (from.HasValue) url += $"&from={from.Value:yyyy-MM-dd}";
            if (to.HasValue) url += $"&to={to.Value:yyyy-MM-dd}";
            return url + $"&utcOffsetMinutes={(int)DateTimeOffset.Now.Offset.TotalMinutes}";
        }

        public async Task<ProductHistoryDto?> GetProductHistoryAsync(int productId, IEnumerable<string> kinds, DateTime? from, DateTime? to,
            int skip, int take)
        {
            var url = $"api/products/{productId}/history?skip={skip}&take={take}&kinds={Uri.EscapeDataString(string.Join(",", kinds))}" + Range(from, to);
            var response = await _http.GetAsync(url);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ProductHistoryDto>();
        }

        public async Task<ItemSalesReportDto?> GetItemSalesAsync(int productId, DateTime from, DateTime to)
        {
            var response = await _http.GetAsync($"api/reports/item-sales?productId={productId}" + Range(from, to));
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ItemSalesReportDto>();
        }

        public async Task<TopItemsReportDto> GetTopItemsAsync(DateTime from, DateTime to) =>
            await _http.GetFromJsonAsync<TopItemsReportDto>("api/reports/top-items?x=1" + Range(from, to)) ?? new();
    }
}
