using System.Net.Http.Json;
using Mercurius.Shared.Common;
using Mercurius.Shared.Configuration;

namespace Mercurius.Client.Services
{
    public class AdjustmentReasonsApiClient
    {
        private readonly HttpClient _http;
        public AdjustmentReasonsApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<AdjustmentReasonDto>> GetAsync(string? search = null)
        {
            var url = "api/adjustment-reasons?search=" + Uri.EscapeDataString(search ?? string.Empty);
            return await _http.GetFromJsonAsync<ListResultDto<AdjustmentReasonDto>>(url) ?? new();
        }

        public async Task<(AdjustmentReasonDto? Created, string? Error)> CreateAsync(CreateAdjustmentReasonRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/adjustment-reasons", request);
            return response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<AdjustmentReasonDto>(), null)
                : (null, await ApiErrors.ReadAsync(response, "The reason couldn't be added."));
        }

        /// <returns>What went wrong, or null when saved.</returns>
        public async Task<string?> UpdateAsync(int id, UpdateAdjustmentReasonRequest request)
        {
            var response = await _http.PutAsJsonAsync($"api/adjustment-reasons/{id}", request);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The reason couldn't be saved.");
        }
    }

    public class ProductCategoriesApiClient
    {
        private readonly HttpClient _http;
        public ProductCategoriesApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<ProductCategoryDto>> GetAsync(string? search = null)
        {
            var url = "api/product-categories?search=" + Uri.EscapeDataString(search ?? string.Empty);
            return await _http.GetFromJsonAsync<ListResultDto<ProductCategoryDto>>(url) ?? new();
        }

        public async Task<List<SupplierOptionDto>> GetSuppliersAsync() =>
            await _http.GetFromJsonAsync<List<SupplierOptionDto>>("api/product-categories/suppliers") ?? new();

        public async Task<(ProductCategoryDto? Created, string? Error)> CreateAsync(CreateProductCategoryRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/product-categories", request);
            return response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<ProductCategoryDto>(), null)
                : (null, await ApiErrors.ReadAsync(response, "The category couldn't be added."));
        }

        /// <returns>What went wrong, or null when saved.</returns>
        public async Task<string?> UpdateAsync(int id, UpdateProductCategoryRequest request)
        {
            var response = await _http.PutAsJsonAsync($"api/product-categories/{id}", request);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The category couldn't be saved.");
        }
    }

    public class LocationsApiClient
    {
        private readonly HttpClient _http;
        public LocationsApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<LocationDto>> GetAsync(string? search = null)
        {
            var url = "api/locations?search=" + Uri.EscapeDataString(search ?? string.Empty);
            return await _http.GetFromJsonAsync<ListResultDto<LocationDto>>(url) ?? new();
        }

        public async Task<(LocationDto? Created, string? Error)> CreateAsync(CreateLocationRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/locations", request);
            return response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<LocationDto>(), null)
                : (null, await ApiErrors.ReadAsync(response, "The branch couldn't be added."));
        }

        /// <returns>What went wrong, or null when saved.</returns>
        public async Task<string?> UpdateAsync(int id, UpdateLocationRequest request)
        {
            var response = await _http.PutAsJsonAsync($"api/locations/{id}", request);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The branch couldn't be saved.");
        }
    }

    public class RefundReasonsApiClient
    {
        private readonly HttpClient _http;
        public RefundReasonsApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<RefundReasonDto>> GetAsync(string? search = null)
        {
            var url = "api/refund-reasons?search=" + Uri.EscapeDataString(search ?? string.Empty);
            return await _http.GetFromJsonAsync<ListResultDto<RefundReasonDto>>(url) ?? new();
        }

        public async Task<(RefundReasonDto? Created, string? Error)> CreateAsync(CreateRefundReasonRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/refund-reasons", request);
            return response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<RefundReasonDto>(), null)
                : (null, await ApiErrors.ReadAsync(response, "The reason couldn't be added."));
        }

        /// <returns>What went wrong, or null when saved.</returns>
        public async Task<string?> UpdateAsync(int id, UpdateRefundReasonRequest request)
        {
            var response = await _http.PutAsJsonAsync($"api/refund-reasons/{id}", request);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The reason couldn't be saved.");
        }
    }

    public class DiscountsApiClient
    {
        private readonly HttpClient _http;
        public DiscountsApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<DiscountDto>> GetAsync() =>
            await _http.GetFromJsonAsync<ListResultDto<DiscountDto>>("api/discounts") ?? new();

        // Creates when there is no id. Returns what went wrong, or null when saved. Online only.
        public async Task<string?> SaveAsync(int? id, SaveDiscountRequest request)
        {
            const string failed = "The discount couldn't be saved.";
            try
            {
                var response = id is int existing
                    ? await _http.PutAsJsonAsync($"api/discounts/{existing}", request)
                    : await _http.PostAsJsonAsync("api/discounts", request);
                return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, failed);
            }
            catch (HttpRequestException)
            {
                return "Saving a discount needs a connection. Try again when you're back online.";
            }
        }
    }

    public class CategoryFieldsApiClient
    {
        private readonly HttpClient _http;
        public CategoryFieldsApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<CategoryFieldDto>> GetAsync()
        {
            return await _http.GetFromJsonAsync<ListResultDto<CategoryFieldDto>>("api/category-fields") ?? new();
        }

        public async Task<List<ProductCategoryDto>> GetCategoriesAsync()
        {
            return await _http.GetFromJsonAsync<List<ProductCategoryDto>>("api/category-fields/categories") ?? new();
        }

        public async Task<(bool Success, string? Error)> CreateAsync(CreateCategoryFieldRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/category-fields", request);
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "Failed to create field."));
        }

        public async Task<(bool Success, string? Error)> UpdateAsync(int id, UpdateCategoryFieldRequest request)
        {
            var response = await _http.PutAsJsonAsync($"api/category-fields/{id}", request);
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "Failed to save field."));
        }
    }
}

namespace Mercurius.Client.Services
{
    // Settings, Loyverse sync. Online only (the endpoints sit under /api/admin, which the offline worker never saves).
    public class LoyverseApiClient
    {
        private readonly HttpClient _http;
        public LoyverseApiClient(HttpClient http) => _http = http;

        public async Task<Mercurius.Shared.Loyverse.LoyverseSettingsDto> GetSettingsAsync() =>
            await _http.GetFromJsonAsync<Mercurius.Shared.Loyverse.LoyverseSettingsDto>("api/admin/loyverse/settings") ?? new();

        public async Task<string?> SaveTokenAsync(string token)
        {
            var response = await _http.PutAsJsonAsync("api/admin/loyverse/token", new Mercurius.Shared.Loyverse.SaveLoyverseTokenRequest { Token = token });
            return response.IsSuccessStatusCode ? null : await ErrorAsync(response);
        }

        public async Task RemoveTokenAsync() => await _http.DeleteAsync("api/admin/loyverse/token");

        public async Task<string?> SaveAutoSyncAsync(int? minutes)
        {
            var response = await _http.PutAsJsonAsync("api/admin/loyverse/auto-sync", new Mercurius.Shared.Loyverse.SaveLoyverseAutoSyncRequest { Minutes = minutes });
            return response.IsSuccessStatusCode ? null : await ErrorAsync(response);
        }

        public async Task<Mercurius.Shared.Loyverse.LoyverseConnectionDto> TestAsync()
        {
            var response = await _http.PostAsync("api/admin/loyverse/test", null);
            return await response.Content.ReadFromJsonAsync<Mercurius.Shared.Loyverse.LoyverseConnectionDto>() ?? new();
        }

        public async Task<string?> StartAsync(Mercurius.Shared.Loyverse.StartLoyverseSyncRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/admin/loyverse/sync", request);
            return response.IsSuccessStatusCode ? null : await ErrorAsync(response);
        }

        public async Task<Mercurius.Shared.Loyverse.LoyverseSyncStatusDto> GetStatusAsync() =>
            await _http.GetFromJsonAsync<Mercurius.Shared.Loyverse.LoyverseSyncStatusDto>("api/admin/loyverse/status") ?? new();

        private static async Task<string> ErrorAsync(HttpResponseMessage response)
        {
            try
            {
                var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                if (body.TryGetProperty("error", out var e)) return e.GetString() ?? "Something went wrong.";
            }
            catch { /* not JSON */ }
            return "Something went wrong. Please try again.";
        }
    }
}

namespace Mercurius.Client.Services
{
    /// <summary>Settings → Receipt reader (online only, admin).</summary>
    public class ReceiptReaderApiClient
    {
        private readonly HttpClient _http;
        public ReceiptReaderApiClient(HttpClient http) => _http = http;

        public async Task<Mercurius.Shared.Shipments.ReceiptReaderSettingsDto> GetAsync() =>
            await _http.GetFromJsonAsync<Mercurius.Shared.Shipments.ReceiptReaderSettingsDto>("api/admin/receipt-reader") ?? new();

        public async Task<string?> SaveModelAsync(string model)
        {
            var response = await _http.PutAsJsonAsync("api/admin/receipt-reader/model", new Mercurius.Shared.Shipments.SaveReceiptReaderModelRequest { Model = model });
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The model couldn't be saved.");
        }

        public async Task<string?> SaveKeyAsync(string provider, string key)
        {
            var response = await _http.PutAsJsonAsync($"api/admin/receipt-reader/key/{provider}", new Mercurius.Shared.Shipments.SaveReceiptReaderKeyRequest { Key = key });
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The key couldn't be saved.");
        }

        public async Task RemoveKeyAsync(string provider) => await _http.DeleteAsync($"api/admin/receipt-reader/key/{provider}");
    }

    /// <summary>Settings → Appearance (online only, admin).</summary>
    public class AppearanceApiClient
    {
        public const long MaxPhotoBytes = 5 * 1024 * 1024;

        private readonly HttpClient _http;
        public AppearanceApiClient(HttpClient http) => _http = http;

        public async Task<AppearanceSettingsDto> GetAsync() =>
            await _http.GetFromJsonAsync<AppearanceSettingsDto>("api/admin/appearance") ?? new();

        public async Task<(AppearanceSettingsDto? Saved, string? Error)> SaveBackgroundAsync(string background) =>
            await ReadAsync(await _http.PutAsJsonAsync("api/admin/appearance/background", new SaveWelcomeBackgroundRequest { Background = background }));

        public async Task<(AppearanceSettingsDto? Saved, string? Error)> UploadPhotoAsync(byte[] jpeg)
        {
            using var content = new MultipartFormDataContent();
            var file = new ByteArrayContent(jpeg);
            file.Headers.ContentType = new("image/jpeg");
            content.Add(file, "file", "background.jpg");
            return await ReadAsync(await _http.PostAsync("api/admin/appearance/photo", content));
        }

        private static async Task<(AppearanceSettingsDto?, string?)> ReadAsync(HttpResponseMessage response) =>
            response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<AppearanceSettingsDto>(), null)
                : (null, await ApiErrors.ReadAsync(response, "The background couldn't be saved."));
    }

    /// <summary>Settings → Tax (online only, admin).</summary>
    public class TaxApiClient
    {
        private readonly HttpClient _http;
        public TaxApiClient(HttpClient http) => _http = http;

        public async Task<Mercurius.Shared.Reports.TaxSettingsDto> GetAsync() =>
            await _http.GetFromJsonAsync<Mercurius.Shared.Reports.TaxSettingsDto>("api/admin/tax") ?? new();

        public async Task<string?> SaveAsync(Mercurius.Shared.Reports.TaxSettingsDto settings)
        {
            var response = await _http.PutAsJsonAsync("api/admin/tax", settings);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The VAT setting couldn't be saved.");
        }
    }

    /// <summary>Settings → Claude connection (online only, admin).</summary>
    public class ApiKeysApiClient
    {
        private readonly HttpClient _http;
        public ApiKeysApiClient(HttpClient http) => _http = http;

        public async Task<List<Mercurius.Shared.ApiKeys.ApiKeyDto>> GetAsync() =>
            await _http.GetFromJsonAsync<List<Mercurius.Shared.ApiKeys.ApiKeyDto>>("api/admin/api-keys") ?? new();

        public async Task<(string? Key, string? Error)> CreateAsync(string name, bool canChange)
        {
            var response = await _http.PostAsJsonAsync("api/admin/api-keys", new Mercurius.Shared.ApiKeys.CreateApiKeyRequest { Name = name, CanChange = canChange });
            if (!response.IsSuccessStatusCode) return (null, await ApiErrors.ReadAsync(response, "The key couldn't be made."));
            return ((await response.Content.ReadFromJsonAsync<Mercurius.Shared.ApiKeys.CreatedApiKeyDto>())?.Key, null);
        }

        public async Task<string?> RevokeAsync(int id)
        {
            var response = await _http.DeleteAsync($"api/admin/api-keys/{id}");
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The key couldn't be revoked.");
        }
    }

    /// <summary>Settings → Receipt names (online only, admin).</summary>
    public class ReceiptNamesApiClient
    {
        private readonly HttpClient _http;
        public ReceiptNamesApiClient(HttpClient http) => _http = http;

        public async Task<List<Mercurius.Shared.Shipments.ReceiptNameDto>> GetAsync(string? search, int supplierId) =>
            await _http.GetFromJsonAsync<List<Mercurius.Shared.Shipments.ReceiptNameDto>>(
                $"api/admin/receipt-names?search={Uri.EscapeDataString(search ?? "")}&supplierId={supplierId}") ?? new();

        public async Task<string?> SaveAsync(int? id, Mercurius.Shared.Shipments.SaveReceiptNameRequest request)
        {
            var response = id is > 0
                ? await _http.PutAsJsonAsync($"api/admin/receipt-names/{id}", request)
                : await _http.PostAsJsonAsync("api/admin/receipt-names", request);
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The receipt name couldn't be saved.");
        }

        public async Task<List<Mercurius.Shared.Common.SupplierOptionDto>> GetSuppliersAsync() =>
            await _http.GetFromJsonAsync<List<Mercurius.Shared.Common.SupplierOptionDto>>("api/admin/receipt-names/suppliers") ?? new();

        public async Task<List<Mercurius.Shared.Shipments.ReceivableProductDto>> SearchProductsAsync(string? search, CancellationToken ct = default) =>
            await _http.GetFromJsonAsync<List<Mercurius.Shared.Shipments.ReceivableProductDto>>(
                $"api/admin/receipt-names/products?search={Uri.EscapeDataString(search ?? "")}", ct) ?? new();

        public async Task<string?> DeleteAsync(int id)
        {
            var response = await _http.DeleteAsync($"api/admin/receipt-names/{id}");
            return response.IsSuccessStatusCode ? null : await ApiErrors.ReadAsync(response, "The receipt name couldn't be removed.");
        }
    }
}
