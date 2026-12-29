using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Products;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    /// <summary>Keeps <see cref="Product.GenericName"/> and <see cref="Product.BrandName"/> in step with the item's name (<see cref="GenericNames"/>).</summary>
    internal static class GenericNameFields
    {
        /// <summary>
        /// Works both out again after the name or the category may have changed, unless somebody typed them: then they aren't what the old name says.
        /// </summary>
        public static void FollowName(Product product, string? oldName, string? category)
        {
            var typed = (product.GenericName != null || product.BrandName != null) && (product.GenericName, product.BrandName) != GenericNames.Split(oldName, "Generic");
            if (!typed) (product.GenericName, product.BrandName) = GenericNames.Split(product.Name, category);
        }

        /// <summary>Emptied stays "", so that it isn't filled in from the name again.</summary>
        public static string Typed(string text) => text.Trim() is var typed && typed.Length > GenericNames.MaxLength ? typed[..GenericNames.MaxLength] : typed;

        /// <summary>
        /// The items from before there were these fields, or before their brand was known (<see cref="GenericNames.IsKnownBrand"/>). Runs at every
        /// start, for every business; after the first time there is nothing left to do.
        /// </summary>
        public static async Task FillInAsync(MercuriusDbContext dbContext, ILogger logger, CancellationToken ct = default)
        {
            var items = await dbContext.Products.IgnoreQueryFilters().Where(p => p.ProductCategory.Name.ToLower().Contains("generic"))
                .Select(p => new { p.Id, p.TenantId, p.Name, p.GenericName, p.BrandName, Category = p.ProductCategory.Name }).ToListAsync(ct);
            var filled = 0;
            foreach (var item in items.Where(i => (i.GenericName == null && i.BrandName == null) || GenericNames.IsKnownBrand(i.GenericName)))
            {
                var (generic, brand) = GenericNames.Split(item.Name, item.Category);
                if (generic == null || (generic, brand) == (item.GenericName, item.BrandName)) continue;
                // Not through the audit trail: hundreds of rows, none of which somebody did.
                filled += await dbContext.Products.IgnoreQueryFilters().Where(p => p.Id == item.Id && p.TenantId == item.TenantId && p.GenericName == item.GenericName)
                    .ExecuteUpdateAsync(p => p.SetProperty(x => x.GenericName, generic).SetProperty(x => x.BrandName, brand), ct);
            }
            if (filled > 0) logger.LogInformation("Filled in the generic name and brand of {Count} items from their names", filled);
        }
    }
}
