using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Components.Forms;
using Mercurius.Shared.Common;
using Mercurius.Shared.Shipments;

namespace Mercurius.Client.Services
{
    public class ShipmentsApiClient
    {
        private readonly HttpClient _http;
        public ShipmentsApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<ShipmentListItemDto>> GetAsync() =>
            await _http.GetFromJsonAsync<ListResultDto<ShipmentListItemDto>>("api/shipments") ?? new();

        public async Task<ShipmentDetailDto?> GetDetailAsync(int id)
        {
            var response = await _http.GetAsync($"api/shipments/{id}");
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ShipmentDetailDto>();
        }

        public async Task<List<SupplierOptionDto>> GetSuppliersAsync() =>
            await _http.GetFromJsonAsync<List<SupplierOptionDto>>("api/shipments/suppliers") ?? new();

        public async Task<List<PurchaseOrderOptionDto>> GetPurchaseOrdersAsync() =>
            await _http.GetFromJsonAsync<List<PurchaseOrderOptionDto>>("api/shipments/purchase-orders") ?? new();

        public async Task<List<ShipmentStatusDto>> GetStatusesAsync() =>
            await _http.GetFromJsonAsync<List<ShipmentStatusDto>>("api/shipments/statuses") ?? new();

        public async Task<List<ReceivableLineDto>> GetPurchaseOrderLinesAsync(int purchaseOrderId) =>
            await _http.GetFromJsonAsync<List<ReceivableLineDto>>($"api/shipments/purchase-orders/{purchaseOrderId}/lines") ?? new();

        public async Task<List<ReceivableProductDto>> SearchProductsAsync(string? search, CancellationToken ct = default) =>
            await _http.GetFromJsonAsync<List<ReceivableProductDto>>($"api/shipments/products?search={Uri.EscapeDataString(search ?? string.Empty)}", ct) ?? new();

        // By a scanned code (ScanListener).
        public Task<List<ReceivableProductDto>> FindProductsAsync(string code) =>
            _http.GetFreshAsync<List<ReceivableProductDto>>("api/shipments/products?code=" + Uri.EscapeDataString(code));

        public async Task<(ReceiptScanResponseDto? Result, string? Error)> ScanReceiptAsync(
            IBrowserFile receipt, int? purchaseOrderId, string? model = null, int? supplierId = null, CancellationToken ct = default)
        {
            using var form = new MultipartFormDataContent();
            // Shrink big phone photos in the browser first (faster upload, and under the 5 MB the
            // Claude reader accepts); 2400 px keeps small receipt print readable.
            try { receipt = await receipt.RequestImageFileAsync("image/jpeg", 2400, 2400); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* keep the original */ }
            var stream = receipt.OpenReadStream(7 * 1024 * 1024, ct);
            var fileContent = new StreamContent(stream);
            if (!string.IsNullOrWhiteSpace(receipt.ContentType))
                fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse(receipt.ContentType);
            form.Add(fileContent, "receipt", Path.GetFileName(receipt.Name));
            return await SendReceiptScanAsync(form, purchaseOrderId, model, supplierId, ct);
        }

        public async Task<(ReceiptScanResponseDto? Result, string? Error)> ScanReceiptAsync(
            CapturedPhoto receipt, int? purchaseOrderId, string? model = null, int? supplierId = null, CancellationToken ct = default)
        {
            using var form = new MultipartFormDataContent();
            var fileContent = new ByteArrayContent(receipt.Content);
            if (!string.IsNullOrWhiteSpace(receipt.ContentType))
                fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse(receipt.ContentType);
            form.Add(fileContent, "receipt", Path.GetFileName(receipt.FileName));
            return await SendReceiptScanAsync(form, purchaseOrderId, model, supplierId, ct);
        }

        private async Task<(ReceiptScanResponseDto? Result, string? Error)> SendReceiptScanAsync(
            MultipartFormDataContent form, int? purchaseOrderId, string? model, int? supplierId, CancellationToken ct)
        {
            // The supplier picks which saved receipt names (Settings → Receipt names) apply.
            if (supplierId is > 0)
                form.Add(new StringContent(supplierId.Value.ToString()), "supplierId");
            if (!string.IsNullOrWhiteSpace(model))
                form.Add(new StringContent(model), "model");
            if (purchaseOrderId is > 0)
                form.Add(new StringContent(purchaseOrderId.Value.ToString()), "purchaseOrderId");

            using var response = await _http.PostAsync("api/shipments/receipt-scan", form, ct);
            if (!response.IsSuccessStatusCode)
                return (null, await ApiErrors.ReadAsync(response, "The receipt couldn't be scanned."));
            return (await response.Content.ReadFromJsonAsync<ReceiptScanResponseDto>(cancellationToken: ct) ?? new(), null);
        }

        public async Task<(bool Success, string? Error)> CreateAsync(CreateShipmentRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/shipments", request);
            return response.IsSuccessStatusCode
                ? (true, null)
                : (false, await ApiErrors.ReadAsync(response, "The shipment couldn't be saved."));
        }
    }
}
