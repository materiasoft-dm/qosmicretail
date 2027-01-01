using Mercurius.Shared.Products;
using Mercurius.Shared.Sales;

namespace Mercurius.Client.Services
{
    /// <summary>The search of the server's item boxes (ProductTextSearch) over this device's copy of the catalog, for when there is no connection.</summary>
    public static class DeviceCatalog
    {
        public static IEnumerable<OfflineProductDto> Search(this IEnumerable<OfflineProductDto> products, string? text, bool categories = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return products.OrderBy(p => p.Name);

            var s = text.Trim();
            var generic = new GenericSearch(s);
            return products.Select(p => (Product: p, IsBrand: !Has(p.Name) && generic.Finds(p.Name, p.GenericName, p.BrandName)))
                .Where(f => f.IsBrand || Has(f.Product.Name) || Has(f.Product.ProductCode) || Has(f.Product.Barcode) || (categories && Has(f.Product.Category)))
                .OrderBy(f => !f.IsBrand ? 0 : f.Product.GenericName?.Contains('+') != true ? 1 : 2).ThenBy(f => f.Product.Name).Select(f => f.Product);

            bool Has(string? field) => field?.Contains(s, StringComparison.OrdinalIgnoreCase) == true;
        }

        /// <summary>As the server lists it. Without its cost, which no device keeps.</summary>
        public static ProductListItemDto ToListItem(OfflineProductDto p) => new()
        {
            Id = p.Id,
            ProductCode = p.ProductCode,
            Barcode = p.Barcode,
            Name = p.Name,
            GenericNotInName = GenericNames.NotInName(p.Name, p.GenericName),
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
