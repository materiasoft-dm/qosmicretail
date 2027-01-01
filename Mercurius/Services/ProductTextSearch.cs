using System;
using System.Collections.Generic;
using System.Linq;
using Mercurius.Repo.Models;
using Mercurius.Shared.Products;

namespace Mercurius.Services
{
    /// <summary>
    /// What every search box for items finds, the best first: the items with what was typed in their name, SKU or barcode, then the other brands of a
    /// typed generic (GenericSearch), and last those that have more in them. The same search over the device's copy of the catalog, without a
    /// connection, is DeviceCatalog.
    /// </summary>
    public static class ProductTextSearch
    {
        // More than anybody reads, and few enough for one query's parameters.
        private const int MostBrands = 500;

        /// <param name="products">With every other filter on it already.</param>
        /// <param name="code">A scanned barcode or SKU, matched exactly (WithCode) instead of the text.</param>
        /// <param name="categories">Whether the text can also be (part of) a category's name.</param>
        public static IOrderedQueryable<Product> Search(this IQueryable<Product> products, string? text, string? code = null, bool categories = false)
        {
            if (!string.IsNullOrWhiteSpace(code)) return products.WithCode(code).OrderBy(p => p.Name);
            if (string.IsNullOrWhiteSpace(text)) return products.OrderBy(p => p.Name);

            var s = text.Trim().ToLowerInvariant();
            var generic = new GenericSearch(s);
            // Compared here and not by the database, which doesn't know that "50 mg" is "50mg" or that Co-Amox is co-amoxiclav.
            var brands = !generic.SaysEnough ? new List<int>() : products.Where(p => p.GenericName != null || p.BrandName != null)
                .Select(p => new { p.Id, p.Name, p.GenericName, p.BrandName }).AsEnumerable()
                .Where(p => p.Name?.Contains(s, StringComparison.OrdinalIgnoreCase) != true && generic.Finds(p.Name, p.GenericName, p.BrandName))
                .Take(MostBrands).Select(p => p.Id).ToList();

            var found = products.Where(p =>
                (p.Name != null && p.Name.ToLower().Contains(s)) ||
                (p.ProductCode != null && p.ProductCode.ToLower().Contains(s)) ||
                (p.Barcode != null && p.Barcode.ToLower().Contains(s)) ||
                (categories && p.ProductCategory != null && p.ProductCategory.Name != null && p.ProductCategory.Name.ToLower().Contains(s)) ||
                brands.Contains(p.Id));
            return brands.Count == 0 ? found.OrderBy(p => p.Name)
                : found.OrderBy(p => !brands.Contains(p.Id) ? 0 : p.GenericName == null || !p.GenericName.Contains("+") ? 1 : 2).ThenBy(p => p.Name);
        }
    }
}
