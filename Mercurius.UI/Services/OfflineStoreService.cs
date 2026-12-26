using Mercurius.Shared.Products;
using Mercurius.Shared.Sales;
using Microsoft.JSInterop;

namespace Mercurius.Client.Services
{
    // One change made on this device that the server hasn't confirmed yet. Everything that can be
    // done offline goes through here, so it's all sent the same way, in order, by SyncService.
    public sealed class OutboxEntry
    {
        public const string Pending = "pending";   // waiting to be sent
        public const string Failed = "failed";     // the server refused it; needs a person (Outbox page)
        public const string Conflict = "conflict"; // someone changed the same record first; needs a decision

        // Also sent as the Idempotency-Key header, so a retry after a lost response is applied once.
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Kind { get; set; } = string.Empty;    // "sale", later "refund", "adjustment", ...
        public string Label { get; set; } = string.Empty;   // what the person sees: "Sale · 3 items · ₱120.00"
        public string Method { get; set; } = "POST";
        public string Url { get; set; } = string.Empty;     // relative API address
        public string Body { get; set; } = string.Empty;    // JSON
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public string Status { get; set; } = Pending;
        public string? Error { get; set; }
        public int Attempts { get; set; }
        public DateTime? LastAttemptUtc { get; set; }
        // For a conflict on a product edit: the version the record is at now, so "overwrite with mine" can retarget the edit.
        public int? ConflictVersion { get; set; }
        // The business (tenant) whose signed-in user made the change. It is only ever sent, listed or
        // counted while someone of that business is signed in on this device, so a shared PC never
        // posts one business's queued sale into another's account. Null for entries saved before
        // this existed (sent as before).
        public int? TenantId { get; set; }
    }

    // The device's product catalog and its outbox. On the web: a thin wrapper over
    // wwwroot/js/offlineStore.js (IndexedDB). The installable app overrides every method with its own
    // SQLite database (Mercurius.App.Core's SqliteOfflineStore).
    public class OfflineStoreService
    {
        private readonly IJSRuntime _js;
        public OfflineStoreService(IJSRuntime js) => _js = js;

        protected OfflineStoreService() => _js = null!;

        public virtual Task ReplaceProductsAsync(List<OfflineProductDto> products) =>
            _js.InvokeVoidAsync("mercuriusOfflineStore.replaceProducts", products).AsTask();

        public virtual async Task<List<OfflineProductDto>> GetAllProductsAsync() =>
            await _js.InvokeAsync<List<OfflineProductDto>>("mercuriusOfflineStore.getAllProducts");

        /// <summary>The items a scanned code means (ScannedCode). Looked for in the browser: bringing the whole catalog over takes a while.</summary>
        public virtual async Task<List<OfflineProductDto>> FindProductsByCodeAsync(string code) =>
            await _js.InvokeAsync<List<OfflineProductDto>>("mercuriusOfflineStore.findProductsByCode", ScannedCode.Forms(code), code.Trim().ToLowerInvariant());

        /// <summary>So a barcode saved without a connection is found here at once. The next catalog brings what the server made of it.</summary>
        public virtual Task SetProductBarcodeAsync(int productId, string barcode) =>
            _js.InvokeVoidAsync("mercuriusOfflineStore.setProductBarcode", productId, barcode).AsTask();

        public virtual Task DecrementProductStockAsync(int productId, int quantity) =>
            _js.InvokeVoidAsync("mercuriusOfflineStore.decrementProductStock", productId, quantity).AsTask();

        public virtual Task PutOutboxEntryAsync(OutboxEntry entry) =>
            _js.InvokeVoidAsync("mercuriusOfflineStore.putOutboxEntry", entry).AsTask();

        public virtual async Task<List<OutboxEntry>> GetOutboxAsync() =>
            await _js.InvokeAsync<List<OutboxEntry>>("mercuriusOfflineStore.getOutbox");

        public virtual Task RemoveOutboxEntryAsync(string id) =>
            _js.InvokeVoidAsync("mercuriusOfflineStore.removeOutboxEntry", id).AsTask();

        // Which business the device's till catalog belongs to (the catalog is cleared when another
        // business signs in on this device).
        public virtual async Task<string?> GetCatalogOwnerAsync() =>
            await _js.InvokeAsync<string?>("localStorage.getItem", CatalogOwnerKey);

        public virtual Task SetCatalogOwnerAsync(string owner) =>
            _js.InvokeVoidAsync("localStorage.setItem", CatalogOwnerKey, owner).AsTask();

        protected const string CatalogOwnerKey = "mercurius.catalogTenant";

        // The Sell page's open ticket (SellTicket), one per person. On the web it belongs to the browser tab, so
        // two tabs can ring up two customers.
        public virtual async Task<string?> GetTicketAsync(string userId) =>
            await _js.InvokeAsync<string?>("sessionStorage.getItem", TicketKey(userId));

        public virtual Task SaveTicketAsync(string userId, string ticket) =>
            _js.InvokeVoidAsync("sessionStorage.setItem", TicketKey(userId), ticket).AsTask();

        protected static string TicketKey(string userId) => "mercurius.ticket." + userId;

        // The queue from before the outbox existed; read once at start to move its sales across.
        public virtual async Task<List<OfflineSaleRequest>> GetLegacyPendingSalesAsync() =>
            await _js.InvokeAsync<List<OfflineSaleRequest>>("mercuriusOfflineStore.getPendingSales");

        public virtual Task RemoveLegacyPendingSaleAsync(Guid syncId) =>
            _js.InvokeVoidAsync("mercuriusOfflineStore.removePendingSale", syncId).AsTask();
    }
}
