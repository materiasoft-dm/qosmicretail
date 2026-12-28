using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;

namespace Mercurius.Services
{
    /// <summary>
    /// Where an item is usually bought: its own supplier (Product.SupplierId), else its category's (ProductCategory.SupplierId), so a new
    /// item has one as soon as it has a category. It only decides what a list or an order starts with. Each order and delivery has a
    /// supplier of its own: when the usual one is out of an item, it simply comes from someone else that time.
    /// </summary>
    internal static class UsualSuppliers
    {
        public const string NotFound = "That supplier doesn't exist.";

        /// <summary>The items usually bought from this supplier. 0: the ones nobody has given a supplier.</summary>
        public static IQueryable<Product> FromSupplier(this IQueryable<Product> products, int supplierId) => supplierId > 0
            ? products.Where(p => (p.SupplierId ?? p.ProductCategory.SupplierId) == supplierId)
            : products.Where(p => (p.SupplierId ?? p.ProductCategory.SupplierId) == null);

        /// <summary>Every supplier's name, the ones that are switched off included: an item can still have one of those.</summary>
        public static Dictionary<int, string> Names(IUnitOfWork unitOfWork) =>
            unitOfWork.Query<Supplier>().ToDictionary(s => s.Id, s => s.Name ?? string.Empty);

        /// <summary>What a request makes of it: null leaves it as it is (older app builds don't send it), 0 takes it away.</summary>
        public static int? Chosen(int? requested, int? current) => requested is not int id ? current : id > 0 ? id : null;

        /// <summary>Only suppliers of this business are found.</summary>
        public static bool Exists(IUnitOfWork unitOfWork, int? requested) =>
            requested is not > 0 || unitOfWork.Query<Supplier>().Any(s => s.Id == requested);
    }
}
