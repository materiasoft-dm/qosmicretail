using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Repositories;

namespace Mercurius.Services
{
    internal static class StaffNames
    {
        /// <summary>Names by user id; someone without a name goes by what they sign in with.</summary>
        public static Dictionary<Guid, string> Of(IUnitOfWork unitOfWork, IEnumerable<Guid> userIds)
        {
            var ids = userIds.Distinct().Select(id => id.ToString()).ToList();
            return unitOfWork.Query<MercuriusUser>().Where(u => ids.Contains(u.Id)).ToList()
                .ToDictionary(u => Guid.Parse(u.Id), u => $"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } name ? name : u.GetSignInName());
        }
    }
}
