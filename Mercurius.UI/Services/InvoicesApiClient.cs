using System.Net.Http.Json;
using Mercurius.Shared.Invoices;

namespace Mercurius.Client.Services
{
    public class InvoicesApiClient
    {
        private readonly HttpClient _http;

        public InvoicesApiClient(HttpClient http)
        {
            _http = http;
        }

        // sortBy: number | date | due | status | paid (see InvoicesApiController.Get).
        // from/to are this device's calendar days (inclusive); its UTC offset goes along so the
        // server can turn them into UTC bounds.
        public async Task<InvoiceListResultDto> GetAsync(string? search, int page, int pageSize,
            string? sortBy = null, bool desc = true, DateTime? from = null, DateTime? to = null, CancellationToken ct = default)
        {
            var url = $"api/invoice-list?search={Uri.EscapeDataString(search ?? string.Empty)}&page={page}&pageSize={pageSize}"
                + $"&sortBy={Uri.EscapeDataString(sortBy ?? string.Empty)}&desc={(desc ? "true" : "false")}";
            if (from.HasValue) url += $"&from={from.Value:yyyy-MM-dd}";
            if (to.HasValue) url += $"&to={to.Value:yyyy-MM-dd}";
            if (from.HasValue || to.HasValue) url += $"&utcOffsetMinutes={(int)DateTimeOffset.Now.Offset.TotalMinutes}";
            var result = await _http.GetFromJsonAsync<InvoiceListResultDto>(url, ct);
            return result ?? new InvoiceListResultDto();
        }

        // sortBy: number | invoice | date (see InvoicesApiController.GetRefunds).
        public async Task<RefundListResultDto> GetRefundsAsync(string? search, int page, int pageSize,
            string? sortBy = null, bool desc = true, CancellationToken ct = default)
        {
            var url = $"api/invoice-list/refunds?search={Uri.EscapeDataString(search ?? string.Empty)}&page={page}&pageSize={pageSize}"
                + $"&sortBy={Uri.EscapeDataString(sortBy ?? string.Empty)}&desc={(desc ? "true" : "false")}";
            var result = await _http.GetFromJsonAsync<RefundListResultDto>(url, ct);
            return result ?? new RefundListResultDto();
        }

        public async Task<InvoiceDetailDto?> GetDetailAsync(int id) => await _http.GetFromJsonAsync<InvoiceDetailDto>($"api/invoice-list/{id}");

        public async Task<(bool Success, string? Error)> RefundWholeInvoiceAsync(int invoiceId, RefundWholeInvoiceRequest request)
        {
            var response = await _http.PostAsJsonAsync($"api/invoice-list/{invoiceId}/refund-all", request);
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "Refund failed."));
        }

        public async Task<(bool Success, string? Error)> CreateRefundAsync(CreateRefundRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/invoice-list/refund", request);
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "Refund failed."));
        }
    }
}
