using System.Linq;
using Mercurius.Repo.Models;
using Mercurius.Shared.Products;

namespace Mercurius.Services
{
    /// <summary>ScannedCode for the database: the items with exactly this barcode, else with exactly this SKU.</summary>
    public static class ProductCodeSearch
    {
        public static IQueryable<Product> WithCode(this IQueryable<Product> products, string code)
        {
            var barcodes = ScannedCode.Forms(code);
            var byBarcode = products.Where(p => p.Barcode != null && barcodes.Contains(p.Barcode.ToLower()));
            if (byBarcode.Any()) return byBarcode;
            var sku = code.Trim().ToLowerInvariant();
            return products.Where(p => p.ProductCode != null && p.ProductCode.ToLower() == sku);
        }
    }
}
