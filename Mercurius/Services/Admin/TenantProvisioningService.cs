using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Account;
using Mercurius.Shared.Configuration;
using Mercurius.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Mercurius.Services.Admin
{
    public class TenantProvisioningResult
    {
        public bool Succeeded { get; init; }
        public Tenant? Tenant { get; init; }
        // True when the failure is specifically "that admin email is taken".
        public bool EmailTaken { get; init; }
        public List<string> Errors { get; init; } = new();
    }

    /// <summary>
    /// Creates a brand-new, fully isolated tenant: its own Tenant row, first branch (Location),
    /// roles (Administrator, Manager, User), admin user and its business type's starter categories and refund reasons — none of it
    /// visible to, or overlapping with, any other tenant's data. Shared
    /// by the classic Platform Admin page and its API. Everything is written in one transaction,
    /// so an admin account Identity rejects (e.g. a weak password) no longer leaves an orphaned
    /// tenant and branch behind.
    /// </summary>
    public class TenantProvisioningService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<MercuriusUser> _userManager;
        private readonly TenantRoles _tenantRoles;
        private readonly ITenantScopeOverride _tenantScope;
        private readonly MercuriusDbContext _dbContext;
        private readonly ILogger<TenantProvisioningService> _logger;

        public TenantProvisioningService(IUnitOfWork unitOfWork, UserManager<MercuriusUser> userManager,
            TenantRoles tenantRoles, ITenantScopeOverride tenantScope, MercuriusDbContext dbContext, ILogger<TenantProvisioningService> logger)
        {
            _unitOfWork = unitOfWork;
            _userManager = userManager;
            _tenantRoles = tenantRoles;
            _tenantScope = tenantScope;
            _dbContext = dbContext;
            _logger = logger;
        }

        /// <summary>Gives a business its type's categories and fields, unless it has any categories already, and refund reasons if it has none.</summary>
        public async Task AddStarterCatalogAsync(int tenantId, string businessType, CancellationToken ct)
        {
            await StarterCatalog.AddRefundReasonsAsync(_dbContext, tenantId, businessType, _logger, ct);
            if (await _dbContext.ProductCategories.IgnoreQueryFilters().AnyAsync(c => c.TenantId == tenantId, ct)) return;
            using (_tenantScope.UseTenant(tenantId))
            {
                await StarterCatalog.SeedAsync(_unitOfWork, _dbContext, tenantId, businessType, _logger, ct);
            }
        }

        // A sign-in name from the business's name, numbered if another business has it ("pnbmexico2").
        // The platform admin can change it on the Tenants page.
        private async Task<string?> FreeSignInNameAsync(string tenantName, CancellationToken ct)
        {
            var name = SignInNames.Suggest(tenantName);
            if (name == null) return null;
            var stem = name.Length > SignInNames.MaxLength - 4 ? name[..(SignInNames.MaxLength - 4)] : name;
            var taken = (await _unitOfWork.Query<Tenant>().IgnoreQueryFilters()
                .Where(t => t.SignInName != null && t.SignInName.StartsWith(stem)).Select(t => t.SignInName!).ToListAsync(ct)).ToHashSet();
            for (var n = 2; taken.Contains(name); n++) name = stem + n;
            return name;
        }

        public async Task<TenantProvisioningResult> CreateAsync(string tenantName, string firstLocationName,
            string? tenantAddress, string? tenantContactNumber, string adminEmail, string adminPassword, CancellationToken ct,
            string businessType, bool? tracksExpiry = null, bool requirePasswordChange = false)
        {
            if (await _userManager.FindByEmailAsync(adminEmail) != null)
            {
                return new TenantProvisioningResult { EmailTaken = true, Errors = { "A user with this email already exists." } };
            }

            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                var tenant = new Tenant
                {
                    Name = tenantName.Trim(),
                    Address = string.IsNullOrWhiteSpace(tenantAddress) ? null : tenantAddress.Trim(),
                    ContactNumber = string.IsNullOrWhiteSpace(tenantContactNumber) ? null : tenantContactNumber.Trim(),
                    BusinessType = businessType,
                    TracksExpiry = tracksExpiry ?? BusinessTypes.Of(businessType).TracksExpiry,
                    SignInName = await FreeSignInNameAsync(tenantName, ct),
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow
                };
                await _unitOfWork.Repository<Tenant>().AddAsync(tenant, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                // The first branch starts with the business's address and number: receipts print the branch's.
                var address = new Address { TenantId = tenant.Id, Line1 = tenant.Address ?? string.Empty, IsActive = true };
                await _unitOfWork.Repository<Address>().AddAsync(address, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                var contactInformation = new ContactInformation { TenantId = tenant.Id, PhoneNumber = tenant.ContactNumber ?? string.Empty };
                await _unitOfWork.Repository<ContactInformation>().AddAsync(contactInformation, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                var location = new Location
                {
                    TenantId = tenant.Id,
                    Name = firstLocationName.Trim(),
                    AddressId = address.Id,
                    ContactInformationId = contactInformation.Id
                };
                await _unitOfWork.Repository<Location>().AddAsync(location, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                var adminUser = new MercuriusUser
                {
                    UserName = adminEmail,
                    Email = adminEmail,
                    EmailConfirmed = true,
                    // Same as the seeded default admin; they can change it under Account settings.
                    FirstName = "Admin",
                    LastName = "User",
                    IsActive = true,
                    TenantId = tenant.Id,
                    MustChangePassword = requirePasswordChange
                };
                var createResult = await _userManager.CreateAsync(adminUser, adminPassword);
                if (!createResult.Succeeded)
                {
                    await _unitOfWork.RollbackTransactionAsync(ct);
                    return new TenantProvisioningResult { Errors = createResult.Errors.Select(e => e.Description).ToList() };
                }
                // The new tenant's own roles; the request runs as the platform admin's tenant, so
                // "Administrator" is resolved as the new tenant's while assigning it.
                await _tenantRoles.EnsureForTenantAsync(tenant.Id);
                using (_tenantScope.UseTenant(tenant.Id))
                {
                    var roleResult = await _userManager.AddToRoleAsync(adminUser, TenantRoles.Administrator);
                    if (!roleResult.Succeeded)
                    {
                        await _unitOfWork.RollbackTransactionAsync(ct);
                        return new TenantProvisioningResult { Errors = roleResult.Errors.Select(e => e.Description).ToList() };
                    }
                }

                await _unitOfWork.Repository<UserCurrentLocation>().AddAsync(
                    new UserCurrentLocation { UserId = adminUser.Id, LocationId = location.Id }, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                await AddStarterCatalogAsync(tenant.Id, businessType, ct);

                await _unitOfWork.CommitTransactionAsync(ct);
                return new TenantProvisioningResult { Succeeded = true, Tenant = tenant };
            }
            catch
            {
                try
                {
                    await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                }
                catch (InvalidOperationException)
                {
                    // Already committed or rolled back — keep the original exception.
                }
                throw;
            }
        }
    }
}
