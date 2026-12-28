using Mercurius.Shared.Products;
using Mercurius.Shared.Sales;
using Microsoft.JSInterop;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// The items there are to sell: the server's, and without a connection this device's own copy of them, which SyncService keeps and which
    /// also knows the stock taken by sales made offline.
    /// </summary>
    public sealed class TillCatalog
    {
        private readonly ProductsApiClient _api;
        private readonly OfflineStoreService _store;
        private readonly SyncService _sync;

        public TillCatalog(ProductsApiClient api, OfflineStoreService store, SyncService sync)
        {
            _api = api;
            _store = store;
            _sync = sync;
        }

        /// <param name="FromDevice">The server couldn't be reached.</param>
        public sealed record Found(List<ProductListItemDto> Items, bool FromDevice);

        public async Task<Found> SearchAsync(string? search, int take, int categoryId = 0)
        {
            try
            {
                if (!_sync.Status.BrowserOnline) throw new HttpRequestException("offline");
                return new((await _api.GetForTillAsync(search, take, categoryId)).Items, false);
            }
            catch
            {
                IEnumerable<OfflineProductDto> found = await _store.GetAllProductsAsync();
                if (categoryId > 0) found = found.Where(p => p.CategoryId == categoryId);
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var s = search.Trim();
                    found = found.Where(p => p.Name.Contains(s, StringComparison.OrdinalIgnoreCase)
                        || p.ProductCode.Contains(s, StringComparison.OrdinalIgnoreCase)
                        || (p.Barcode != null && p.Barcode.Contains(s, StringComparison.OrdinalIgnoreCase)));
                }
                return new(found.OrderBy(p => p.Name).Take(take).Select(ToListItem).ToList(), true);
            }
        }

        /// <summary>
        /// The items with exactly this barcode or SKU. This device is asked first, so a scan never waits for the connection; the server only
        /// about a code the device doesn't know, which may be a new item's. When it can't be reached, nothing has the code as far as is known.
        /// </summary>
        public async Task<List<ProductListItemDto>> FindByCodeAsync(string code)
        {
            try
            {
                if (await _store.FindProductsByCodeAsync(code) is { Count: > 0 } found) return found.Select(ToListItem).ToList();
            }
            catch (JSException)
            {
                // This device keeps nothing (a private window).
            }
            if (_sync.Status.IsOffline) return new();
            try
            {
                return await _api.FindAsync(code);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                return new();
            }
        }

        private static ProductListItemDto ToListItem(OfflineProductDto p) => new()
        {
            Id = p.Id,
            ProductCode = p.ProductCode,
            Barcode = p.Barcode,
            Name = p.Name,
            Category = p.Category,
            Supplier = p.Supplier,
            Stock = p.Stock,
            SalePrice = p.SalePrice,
            LowStockCount = p.LowStockCount,
            IsActive = true,
            GCashKind = p.GCashKind
        };
    }
}
