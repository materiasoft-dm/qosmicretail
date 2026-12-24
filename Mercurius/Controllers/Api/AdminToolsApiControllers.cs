using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Admin;
using Mercurius.Services.Auditing;
using Mercurius.Shared.Account;
using Mercurius.Shared.Admin;
using Mercurius.Shared.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Mercurius.Controllers.Api
{
    // The daily SQLite snapshots. Under SQL Server there are none (the hosting provider backs up).
    [ApiController]
    [Route("api/admin/backups")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_DATABASE_BACKUPS)]
    public class DatabaseBackupsApiController : ControllerBase
    {
        private readonly DatabaseBackupService _backupService;
        private readonly IAuditLogger _audit;
        private readonly bool _isSqliteProvider;

        public DatabaseBackupsApiController(DatabaseBackupService backupService, IConfiguration configuration, IAuditLogger audit)
        {
            _backupService = backupService;
            _audit = audit;
            _isSqliteProvider = !string.Equals(configuration.GetValue<string>("DatabaseProvider"), "SqlServer", StringComparison.OrdinalIgnoreCase);
        }

        [HttpGet]
        public ActionResult<DatabaseBackupsDto> Get()
        {
            if (!_isSqliteProvider) return Ok(new DatabaseBackupsDto { Enabled = false });

            var backups = new List<DatabaseBackupDto>();
            var directory = _backupService.BackupDirectory;
            if (Directory.Exists(directory))
            {
                foreach (var file in Directory.GetFiles(directory, "*.sqlite").OrderByDescending(f => f))
                {
                    var fi = new FileInfo(file);
                    backups.Add(new DatabaseBackupDto { FileName = fi.Name, CreatedUtc = fi.CreationTimeUtc, SizeBytes = fi.Length });
                }
            }
            return Ok(new DatabaseBackupsDto { Enabled = true, Backups = backups });
        }

        [HttpGet("{fileName}")]
        public async Task<IActionResult> Download(string fileName)
        {
            if (!_isSqliteProvider) return NotFound();

            // Only files directly inside the backup folder — never a path that escapes it.
            var backupDir = Path.GetFullPath(_backupService.BackupDirectory);
            var path = Path.GetFullPath(Path.Combine(backupDir, fileName));
            if (!path.StartsWith(backupDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !System.IO.File.Exists(path))
            {
                return NotFound();
            }
            await _audit.LogAsync(AuditActions.BackupDownloaded, $"Downloaded the database backup {Path.GetFileName(path)}"); // it holds every business's data
            return PhysicalFile(path, "application/octet-stream", Path.GetFileName(path));
        }
    }

    // Tenants — outside every tenant's boundary, so gated on the PlatformAdmin policy
    // (MercuriusUser.IsPlatformAdmin), never on a ModuleRegistry page a tenant's own Administrator
    // role could be granted. Deliberately ignores the tenant query filter.
    [ApiController]
    [Route("api/platform/tenants")]
    [Authorize(Policy = "PlatformAdmin")]
    public class PlatformAdminApiController : ControllerBase
    {
        private readonly MercuriusDbContext _dbContext;
        private readonly TenantProvisioningService _provisioning;
        private readonly TenantStatus _tenantStatus;
        private readonly UserManager<MercuriusUser> _userManager;

        public PlatformAdminApiController(MercuriusDbContext dbContext, TenantProvisioningService provisioning, TenantStatus tenantStatus,
            UserManager<MercuriusUser> userManager)
        {
            _dbContext = dbContext;
            _provisioning = provisioning;
            _tenantStatus = tenantStatus;
            _userManager = userManager;
        }

        [HttpGet]
        public async Task<ActionResult<List<TenantDto>>> Get(CancellationToken ct = default)
        {
            var tenants = await _dbContext.Tenants.IgnoreQueryFilters().OrderBy(t => t.Id).ToListAsync(ct);
            // Counts per tenant in one grouped query each (locations are tenant-filtered, hence
            // IgnoreQueryFilters; users aren't filtered at all).
            var branchCounts = await _dbContext.Locations.IgnoreQueryFilters()
                .GroupBy(l => l.TenantId).Select(g => new { TenantId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);
            var userCounts = await _dbContext.Users
                .GroupBy(u => u.TenantId).Select(g => new { TenantId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);

            return Ok(tenants.Select(t => ToDto(t,
                branchCounts.TryGetValue(t.Id, out var branches) ? branches : 0,
                userCounts.TryGetValue(t.Id, out var users) ? users : 0)).ToList());
        }

        [HttpPost]
        public async Task<IActionResult> Create(CreateTenantRequestDto request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.TenantName) || string.IsNullOrWhiteSpace(request.FirstLocationName)
                || string.IsNullOrWhiteSpace(request.AdminPassword))
            {
                return BadRequest(new { error = "Business name, first branch, admin email and password are required." });
            }
            if (!MailAddress.TryCreate(request.AdminEmail?.Trim(), out _))
            {
                return BadRequest(new { error = "Enter a valid admin email address." });
            }
            if (!BusinessTypes.IsValid(request.BusinessType))
            {
                return BadRequest(new { error = "Choose what type of business it is." });
            }
            var detailsError = ValidateDetails(request.Address, request.ContactNumber);
            if (detailsError != null) return BadRequest(new { error = detailsError });

            var result = await _provisioning.CreateAsync(request.TenantName, request.FirstLocationName,
                request.Address, request.ContactNumber, request.AdminEmail!.Trim(), request.AdminPassword, ct,
                request.BusinessType!, request.TracksExpiry, request.RequirePasswordChange);
            if (!result.Succeeded)
            {
                return BadRequest(new { error = string.Join(" ", result.Errors) });
            }
            return Ok(ToDto(result.Tenant!, branchCount: 1, userCount: 1));
        }

        [HttpPut("{id:int}")]
        public async Task<ActionResult<TenantDto>> Update(int id, UpdateTenantRequestDto request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return BadRequest(new { error = "Business name is required." });
            }
            var detailsError = ValidateDetails(request.Address, request.ContactNumber);
            if (detailsError != null) return BadRequest(new { error = detailsError });

            if (request.BusinessType != null && !BusinessTypes.IsValid(request.BusinessType))
            {
                return BadRequest(new { error = "Choose what type of business it is." });
            }

            var tenant = await _dbContext.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant == null) return NotFound();

            if (request.SignInName != null)
            {
                var signInError = await SetSignInNameAsync(tenant, SignInNames.Clean(request.SignInName), ct);
                if (signInError != null) return BadRequest(new { error = signInError });
            }

            tenant.Name = request.Name.Trim();
            tenant.Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
            tenant.ContactNumber = string.IsNullOrWhiteSpace(request.ContactNumber) ? null : request.ContactNumber.Trim();
            // A new type changes wording and what is shown, never existing categories, fields or products.
            var typeChanged = request.BusinessType != null && request.BusinessType != tenant.BusinessType;
            if (typeChanged) tenant.BusinessType = request.BusinessType!;
            if (request.TracksExpiry is bool tracksExpiry) tenant.TracksExpiry = tracksExpiry;
            await _dbContext.SaveChangesAsync(ct);
            if (typeChanged) await _provisioning.AddStarterCatalogAsync(tenant.Id, tenant.BusinessType, ct);

            var branches = await _dbContext.Locations.IgnoreQueryFilters().CountAsync(l => l.TenantId == id, ct);
            var users = await _dbContext.Users.CountAsync(u => u.TenantId == id, ct);
            return Ok(ToDto(tenant, branches, users));
        }

        // Suspend (IsActive = false) or reactivate a business. A suspended business's staff can't
        // sign in (MercuriusSignInManager), its app tokens are refused (Program.cs OnTokenValidated),
        // and every user's security stamp changes so open browser sessions end at the next
        // 5-minute stamp check. Its data is kept as it is. A business that has a platform admin in
        // it can't be suspended, so the operator can never lock themselves out.
        [HttpPut("{id:int}/active")]
        public async Task<ActionResult<TenantDto>> SetActive(int id, SetTenantActiveRequestDto request, CancellationToken ct = default)
        {
            var tenant = await _dbContext.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == id, ct);
            if (tenant == null) return NotFound();

            var users = await _dbContext.Users.Where(u => u.TenantId == id).ToListAsync(ct);
            if (!request.IsActive && users.Any(u => u.IsPlatformAdmin))
            {
                return BadRequest(new { error = "This business has a platform administrator in it, so it can't be suspended." });
            }

            if (tenant.IsActive != request.IsActive)
            {
                tenant.IsActive = request.IsActive;
                if (!request.IsActive)
                {
                    foreach (var user in users) user.SecurityStamp = Guid.NewGuid().ToString();
                }
                await _dbContext.SaveChangesAsync(ct);
                _tenantStatus.Forget(id);
            }

            var branches = await _dbContext.Locations.IgnoreQueryFilters().CountAsync(l => l.TenantId == id, ct);
            return Ok(ToDto(tenant, branches, users.Count));
        }

        // Sets the business half of business\username. Existing usernames carry it, so they are renamed
        // with it (saved together by the caller); passwords and open sessions aren't affected.
        private async Task<string?> SetSignInNameAsync(Tenant tenant, string name, CancellationToken ct)
        {
            if (name == (tenant.SignInName ?? string.Empty)) return null;

            var staff = new List<MercuriusUser>();
            if (tenant.SignInName != null)
            {
                var oldPrefix = SignInNames.Combine(tenant.SignInName, string.Empty);
                staff = (await _dbContext.Users.Where(u => u.TenantId == tenant.Id).ToListAsync(ct))
                    .Where(u => u.UserName != null && u.UserName.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (name.Length == 0)
            {
                if (staff.Count > 0) return "Staff here sign in with usernames, so the sign-in name can be changed but not removed.";
                tenant.SignInName = null;
                return null;
            }
            if (!SignInNames.IsValidBusiness(name)) return $"The sign-in name is {SignInNames.BusinessRule}";
            if (await _dbContext.Tenants.IgnoreQueryFilters().AnyAsync(t => t.SignInName == name && t.Id != tenant.Id, ct))
            {
                return "Another business already uses that sign-in name.";
            }

            foreach (var user in staff)
            {
                user.UserName = SignInNames.Combine(name, user.UserName![(tenant.SignInName!.Length + 1)..]);
                user.NormalizedUserName = _userManager.NormalizeName(user.UserName);
            }
            tenant.SignInName = name;
            return null;
        }

        private static string? ValidateDetails(string? address, string? contactNumber) =>
            address?.Trim().Length > 500 ? "The address can be at most 500 characters."
            : contactNumber?.Trim().Length > 50 ? "The contact number can be at most 50 characters."
            : null;

        private static TenantDto ToDto(Tenant t, int branchCount, int userCount) => new()
        {
            Id = t.Id,
            Name = t.Name,
            Address = t.Address,
            ContactNumber = t.ContactNumber,
            BusinessType = t.BusinessType,
            TracksExpiry = t.TracksExpiry,
            SignInName = t.SignInName,
            IsActive = t.IsActive,
            CreatedDate = t.CreatedDate,
            BranchCount = branchCount,
            UserCount = userCount
        };
    }
}
