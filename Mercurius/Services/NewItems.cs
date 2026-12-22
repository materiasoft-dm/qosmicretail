using System.Linq;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;

namespace Mercurius.Services
{
    // Items added without an SKU have only their name to tell them apart, so the name mustn't be taken already.
    public static class NewItems
    {
        // Null when no active item has this name, else what to tell the user.
        public static string? AlreadyHere(IUnitOfWork unitOfWork, string name)
        {
            var wanted = name.Trim().ToLowerInvariant();
            var same = unitOfWork.Query<Product>().Where(p => p.IsActive && p.Name != null && p.Name.ToLower() == wanted)
                .Select(p => new { p.Name, p.ProductCode }).FirstOrDefault();
            return same == null ? null : $"\"{same.Name}\" is already in your products (SKU {same.ProductCode}). Search for it instead.";
        }
    }
}
