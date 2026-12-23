using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Configuration;

namespace Mercurius.Services
{
    /// <summary>What kind of business the signed-in user works in, and whether it keeps batch numbers and expiry dates.</summary>
    public sealed record TenantBusiness(BusinessTypeInfo Type, bool TracksExpiry)
    {
        public static async Task<TenantBusiness> OfAsync(IUnitOfWork unitOfWork, ClaimsPrincipal user, CancellationToken ct = default)
        {
            // Tenants aren't query-filtered: only ever the signed-in user's own.
            var tenant = int.TryParse(user.FindFirstValue(MercuriusClaimTypes.TenantId), out var id)
                ? await unitOfWork.Repository<Tenant>().GetByIdAsync(id, ct)
                : null;
            return new TenantBusiness(BusinessTypes.Of(tenant?.BusinessType), tenant?.TracksExpiry ?? true);
        }
    }
}
