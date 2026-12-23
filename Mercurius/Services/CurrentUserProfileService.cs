using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Microsoft.EntityFrameworkCore;
using Mercurius.Shared.Account;
using Mercurius.Shared.Configuration;
using Microsoft.Extensions.Configuration;

namespace Mercurius.Services
{
    /// <summary>
    /// Builds the signed-in user's profile for the app shell: identity, tenant, the branch they
    /// work in and the branches they can switch to. Used by api/account/me and, during server
    /// prerendering, directly (so the first HTML already shows the right branch without a round trip).
    /// </summary>
    public class CurrentUserProfileService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly bool _isSqliteProvider;

        public CurrentUserProfileService(IUnitOfWork unitOfWork, IConfiguration configuration)
        {
            _unitOfWork = unitOfWork;
            _isSqliteProvider = !string.Equals(configuration.GetValue<string>("DatabaseProvider"), "SqlServer", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<CurrentUserDto> GetAsync(ClaimsPrincipal user, CancellationToken ct = default)
        {
            if (user.Identity is not { IsAuthenticated: true })
            {
                return new CurrentUserDto { IsAuthenticated = false };
            }

            int.TryParse(user.FindFirstValue(MercuriusClaimTypes.TenantId), out var tenantId);
            Tenant? tenant = null;
            if (tenantId > 0)
            {
                tenant = await _unitOfWork.Repository<Tenant>().GetByIdAsync(tenantId, ct);
            }

            var business = BusinessTypes.Of(tenant?.BusinessType);

            // Same resolution as the old header: the user's saved branch, else the first one.
            var locations = _unitOfWork.Query<Location>().OrderBy(l => l.Name).ToList();
            var currentLocationId = await CurrentLocationIdAsync(user, ct);
            var current = locations.FirstOrDefault(l => l.Id == currentLocationId) ?? locations.FirstOrDefault();

            var (address, phone) = await BranchContactAsync(_unitOfWork, current?.Id ?? 0, ct);
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            var photo = _unitOfWork.Query<MercuriusUser>().Where(u => u.Id == userId).Select(u => u.PhotoFilename).FirstOrDefault();

            return new CurrentUserDto
            {
                IsAuthenticated = true,
                PhotoUrl = photo == null ? null : ProductImageStore.Url(tenantId, photo),
                UserName = user.Identity.Name,
                Email = user.FindFirstValue(ClaimTypes.Email) ?? user.Identity.Name,
                FullName = user.FindFirstValue(ClaimTypes.GivenName) ?? user.Identity.Name,
                Roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(),
                Pages = user.FindAll(MercuriusClaimTypes.AccessPages).Select(c => c.Value).ToList(),
                TenantId = tenantId,
                TenantName = tenant?.Name,
                BusinessType = business.Key,
                TracksExpiry = tenant?.TracksExpiry ?? true,
                WelcomeBackground = WelcomeBackgrounds.Resolve(tenant?.WelcomeBackground, tenant?.WelcomePhotoFilename != null, business.WelcomeBackground),
                WelcomePhotoUrl = tenant?.WelcomePhotoFilename == null ? null : ProductImageStore.Url(tenantId, tenant.WelcomePhotoFilename),
                IsPlatformAdmin = user.HasClaim(MercuriusClaimTypes.IsPlatformAdmin, "true"),
                CurrentLocationId = current?.Id,
                CurrentLocationName = current?.Name,
                CurrentLocationAddress = address,
                CurrentLocationPhone = phone,
                VatRate = tenant is { ShowVat: true } ? tenant.VatRate : 0,
                // Inactive branches can't be switched to — except the one the user is already in.
                Branches = locations.Where(l => l.IsActive || l.Id == current?.Id)
                    .Select(l => new BranchOptionDto { Id = l.Id, Name = l.Name ?? string.Empty }).ToList(),
                DatabaseBackupsEnabled = _isSqliteProvider
            };
        }

        // A branch's address on one line and its phone number, as printed on receipts; null when not filled in.
        public static async Task<(string? Address, string? Phone)> BranchContactAsync(IUnitOfWork unitOfWork, int locationId, CancellationToken ct)
        {
            var branch = await unitOfWork.Query<Location>().Where(l => l.Id == locationId)
                .Select(l => new { l.Address.Line1, l.Address.Line2, l.Address.CityTown, l.Address.Province, l.ContactInformation.PhoneNumber, l.ContactInformation.MobilePhoneNumber })
                .FirstOrDefaultAsync(ct);
            if (branch == null) return (null, null);
            string? Join(string separator, params string?[] parts) =>
                string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim())) is { Length: > 0 } text ? text : null;
            return (Join(", ", branch.Line1, branch.Line2, branch.CityTown, branch.Province), Join(" / ", branch.PhoneNumber, branch.MobilePhoneNumber));
        }

        private async Task<int> CurrentLocationIdAsync(ClaimsPrincipal user, CancellationToken ct)
        {
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId)) return 0;
            var matches = await _unitOfWork.Repository<UserCurrentLocation>().FindAsync(c => c.UserId == userId, ct);
            return matches.FirstOrDefault()?.LocationId ?? 0;
        }
    }
}
