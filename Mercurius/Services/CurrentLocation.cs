using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;

namespace Mercurius.Services
{
    /// <summary>
    /// The branch (Location) the signed-in user currently works in — set with the branch switcher
    /// (UserCurrentLocation). Sales, stock adjustments, shipments and dashboard figures are recorded
    /// against / scoped to it. Always one of the user's own tenant's branches (its first one when they
    /// have never picked one); 0 only when the tenant has no branch at all.
    /// </summary>
    internal static class CurrentLocation
    {
        public static async Task<int> GetIdAsync(IUnitOfWork unitOfWork, ClaimsPrincipal user)
        {
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
            {
                return 0;
            }

            var matches = await unitOfWork.Repository<UserCurrentLocation>().FindAsync(c => c.UserId == userId);
            var chosen = matches.FirstOrDefault()?.LocationId ?? 0;

            // Only ever one of this tenant's own branches (Query<Location>() is tenant-filtered):
            // a saved choice that isn't (never picked, deleted, or somehow another business's)
            // falls back to this business's first branch, so nothing is recorded against a branch
            // outside the business or against no branch at all.
            var branches = unitOfWork.Query<Location>();
            if (chosen > 0 && branches.Any(l => l.Id == chosen)) return chosen;
            return branches.OrderByDescending(l => l.IsActive).ThenBy(l => l.Id).Select(l => l.Id).FirstOrDefault();
        }
    }
}
