using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Auditing;
using Mercurius.Shared.Account;
using Mercurius.Shared.Admin;
using Mercurius.Shared.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Controllers.Api
{
    // User management for the signed-in admin's own tenant. MercuriusUser is deliberately not
    // covered by the tenant query filter (sign-in has to find a user before any tenant is known),
    // so every action here filters by TenantId explicitly: another tenant's users are neither
    // listed nor reachable by id (they 404). Roles are replaced wholesale on AssignRoles, and
    // nobody can deactivate their own account.
    [ApiController]
    [Route("api/users")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.ADMIN_USERS_MANAGEMENT)]
    public class UsersApiController : ControllerBase
    {
        private readonly UserManager<MercuriusUser> _userManager;
        private readonly RoleManager<MercuriusRole> _roleManager;
        private readonly ICurrentTenantContext _tenant;
        private readonly IAuditLogger _auditLogger;
        private readonly IUnitOfWork _unitOfWork;
        private readonly Mercurius.Services.StaffPhotos _photos;

        public UsersApiController(UserManager<MercuriusUser> userManager, RoleManager<MercuriusRole> roleManager,
            ICurrentTenantContext tenant, IAuditLogger auditLogger, IUnitOfWork unitOfWork, Mercurius.Services.StaffPhotos photos)
        {
            _userManager = userManager;
            _roleManager = roleManager;
            _tenant = tenant;
            _auditLogger = auditLogger;
            _unitOfWork = unitOfWork;
            _photos = photos;
        }

        // Database Administrator reaches every tenant's data, so a tenant's own user managers can
        // neither hand it out nor take it away; only a platform admin changes who holds it.
        private const string DatabaseAdministratorRole = Mercurius.Common.ModuleRegistry.DatabaseAdministratorRole;

        private bool CallerIsPlatformAdmin => User.HasClaim(MercuriusClaimTypes.IsPlatformAdmin, "true");

        [HttpGet]
        public async Task<ActionResult<ListResultDto<UserListItemDto>>> Get(bool showDeactivated = false)
        {
            var tenantId = _tenant.TenantId;
            var currentUserId = _userManager.GetUserId(User);
            var roleIdsByName = _roleManager.Roles.Where(r => r.Name != null).ToDictionary(r => r.Name!, r => r.Id);

            var users = _userManager.Users
                .Where(u => u.TenantId == tenantId && (showDeactivated || u.IsActive))
                .OrderBy(u => u.UserName).Take(500).ToList();
            var items = new List<UserListItemDto>();
            foreach (var u in users)
            {
                var roles = await _userManager.GetRolesAsync(u);
                items.Add(new UserListItemDto
                {
                    Id = u.Id,
                    UserName = u.UserName ?? string.Empty,
                    Email = u.Email ?? string.Empty,
                    FirstName = u.FirstName ?? string.Empty,
                    LastName = u.LastName ?? string.Empty,
                    Roles = string.Join(", ", roles.OrderBy(r => r)),
                    RoleIds = roles.Where(roleIdsByName.ContainsKey).Select(r => roleIdsByName[r]).ToList(),
                    IsActive = u.IsActive,
                    IsLockedOut = u.LockoutEnd.HasValue && u.LockoutEnd.Value > DateTimeOffset.UtcNow,
                    IsCurrentUser = u.Id == currentUserId,
                    PhotoUrl = Mercurius.Services.StaffPhotos.Url(u),
                    MustChangePassword = u.MustChangePassword
                });
            }
            return Ok(new ListResultDto<UserListItemDto> { Items = items, Total = items.Count });
        }

        [HttpGet("roles")]
        public ActionResult<List<RoleDto>> GetRoles()
        {
            var items = _roleManager.Roles.OrderBy(r => r.Name).Select(r => new RoleDto { Id = r.Id, Name = r.Name ?? string.Empty }).ToList();
            return Ok(items);
        }

        // The business half of business\username, for the Add user form.
        [HttpGet("sign-in-name")]
        public async Task<ActionResult<BusinessSignInDto>> GetBusinessSignIn() =>
            Ok(new BusinessSignInDto { SignInName = await BusinessSignInNameAsync() });

        private Task<string?> BusinessSignInNameAsync()
        {
            var tenantId = _tenant.TenantId;
            return _unitOfWork.Query<Tenant>().Where(t => t.Id == tenantId).Select(t => t.SignInName).FirstOrDefaultAsync();
        }

        [HttpPost]
        public async Task<IActionResult> Create(CreateUserRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.FirstName))
            {
                return BadRequest(new { error = "First name is required." });
            }

            string signInName;
            string? email = null;
            if (!string.IsNullOrWhiteSpace(request.Username))
            {
                var username = SignInNames.Clean(request.Username);
                if (!SignInNames.IsValidUsername(username))
                {
                    return BadRequest(new { error = $"A username is {SignInNames.UsernameRule}" });
                }
                var business = await BusinessSignInNameAsync();
                if (business == null)
                {
                    return BadRequest(new { error = "This business has no sign-in name yet, so staff can't have usernames. Ask the Mercurius administrator to set it under Settings → Tenants." });
                }
                signInName = SignInNames.Combine(business, username);
                if (await _userManager.FindByNameAsync(signInName) != null)
                {
                    return BadRequest(new { error = $"The username \"{username}\" is already used in this business." });
                }
            }
            else
            {
                email = (request.Email ?? string.Empty).Trim();
                if (email.Length == 0)
                {
                    return BadRequest(new { error = "Enter a username or an email." });
                }
                if (!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email))
                {
                    return BadRequest(new { error = "Enter a valid email address." });
                }
                if (await _userManager.FindByEmailAsync(email) != null || await _userManager.FindByNameAsync(email) != null)
                {
                    return BadRequest(new { error = "An account with that email already exists." });
                }
                signInName = email;
            }

            var user = new MercuriusUser
            {
                UserName = signInName,
                Email = email,
                EmailConfirmed = email != null,
                FirstName = request.FirstName.Trim(),
                LastName = (request.LastName ?? string.Empty).Trim(),
                IsActive = true,
                TenantId = _tenant.TenantId,
                MustChangePassword = request.RequirePasswordChange
            };
            var roleNames = await ResolveRoleNamesAsync(request.RoleIds);
            if (!CallerIsPlatformAdmin && roleNames.Contains(DatabaseAdministratorRole)) return DatabaseRolePlatformAdminOnly();

            IdentityResult result;
            if (IsDefaultTemporary(request.Password, user.MustChangePassword))
            {
                // Without the password argument Identity doesn't apply the password rules.
                user.PasswordHash = _userManager.PasswordHasher.HashPassword(user, TemporaryPassword.Default);
                result = await _userManager.CreateAsync(user);
            }
            else
            {
                result = await _userManager.CreateAsync(user, request.Password ?? string.Empty);
            }
            if (!result.Succeeded) return BadRequest(new { error = Describe(result) });

            foreach (var roleName in roleNames)
            {
                await _userManager.AddToRoleAsync(user, roleName);
            }
            return Ok(new { id = user.Id });
        }

        [HttpPost("{id}/roles")]
        public async Task<IActionResult> AssignRoles(string id, AssignUserRolesRequest request)
        {
            var user = await FindInTenantAsync(id);
            if (user == null) return NotFound();
            if (user.IsPlatformAdmin && !CallerIsPlatformAdmin) return PlatformAdminOnly();

            var currentRoles = await _userManager.GetRolesAsync(user);
            var roleNames = await ResolveRoleNamesAsync(request.RoleIds);
            if (!CallerIsPlatformAdmin && currentRoles.Contains(DatabaseAdministratorRole) != roleNames.Contains(DatabaseAdministratorRole))
            {
                return DatabaseRolePlatformAdminOnly();
            }

            if (currentRoles.Count > 0) await _userManager.RemoveFromRolesAsync(user, currentRoles);
            foreach (var roleName in roleNames)
            {
                await _userManager.AddToRoleAsync(user, roleName);
            }
            return Ok();
        }

        [HttpPost("{id}/active")]
        public async Task<IActionResult> SetActive(string id, SetUserActiveRequest request)
        {
            if (_userManager.GetUserId(User) == id)
            {
                return BadRequest(new { error = "You cannot change your own active status." });
            }

            var user = await FindInTenantAsync(id);
            if (user == null) return NotFound();
            if (user.IsPlatformAdmin && !CallerIsPlatformAdmin) return PlatformAdminOnly();

            user.IsActive = request.Activate;
            await _userManager.UpdateAsync(user);
            // Deactivating signs them out everywhere: the stamp is what browser sessions are
            // re-checked against (Program.cs) and what mobile tokens carry. Reactivating changes
            // it too, which is harmless — they just sign in again.
            await _userManager.UpdateSecurityStampAsync(user);
            // The audit trail records the IsActive change itself (AuditSaveChangesInterceptor).
            return Ok();
        }

        // Sets a new password for a user who forgot theirs, and clears any sign-in lockout. Their
        // other sessions are signed out (the security stamp changes).
        [HttpPost("{id}/password")]
        public async Task<IActionResult> ResetPassword(string id, ResetUserPasswordRequest request)
        {
            var user = await FindInTenantAsync(id);
            if (user == null) return NotFound();
            if (user.IsPlatformAdmin && !CallerIsPlatformAdmin) return PlatformAdminOnly();

            // Never on your own account: you'd be asked to change the password you just chose.
            user.MustChangePassword = request.RequirePasswordChange && user.Id != _userManager.GetUserId(User);
            // Whoever knew the old password could have set the PIN: they set a new one after signing in.
            user.PinHash = null;
            user.PinFailedCount = 0;
            IdentityResult result;
            if (IsDefaultTemporary(request.NewPassword, user.MustChangePassword))
            {
                user.PasswordHash = _userManager.PasswordHasher.HashPassword(user, TemporaryPassword.Default);
                // Saves the user too, and signs out their other sessions like ResetPasswordAsync does.
                result = await _userManager.UpdateSecurityStampAsync(user);
            }
            else
            {
                var token = await _userManager.GeneratePasswordResetTokenAsync(user);
                result = await _userManager.ResetPasswordAsync(user, token, request.NewPassword ?? string.Empty);
            }
            if (!result.Succeeded) return BadRequest(new { error = Describe(result) });

            await _userManager.SetLockoutEndDateAsync(user, null);
            await _userManager.ResetAccessFailedCountAsync(user);
            await _auditLogger.LogAsync(AuditActions.PasswordReset, $"Password reset for {user.GetSignInName()}",
                entityType: nameof(MercuriusUser), entityId: user.Id);
            return Ok();
        }

        // The staff member's picture, uploaded for them (they can also do it in Account settings).
        [HttpPost("{id}/photo")]
        [RequestSizeLimit(Mercurius.Services.StaffPhotos.MaxBytes + 64 * 1024)]
        public async Task<ActionResult<UserPhotoDto>> UploadPhoto(string id, IFormFile? file, CancellationToken ct)
        {
            var user = await FindInTenantAsync(id);
            if (user == null) return NotFound();
            if (user.IsPlatformAdmin && !CallerIsPlatformAdmin) return PlatformAdminOnly();
            var error = await _photos.SaveAsync(user, file, ct);
            return error != null ? BadRequest(new { error }) : Ok(new UserPhotoDto { PhotoUrl = Mercurius.Services.StaffPhotos.Url(user) });
        }

        [HttpDelete("{id}/photo")]
        public async Task<ActionResult<UserPhotoDto>> RemovePhoto(string id)
        {
            var user = await FindInTenantAsync(id);
            if (user == null) return NotFound();
            if (user.IsPlatformAdmin && !CallerIsPlatformAdmin) return PlatformAdminOnly();
            var error = await _photos.RemoveAsync(user);
            return error != null ? BadRequest(new { error }) : Ok(new UserPhotoDto());
        }

        private async Task<MercuriusUser?> FindInTenantAsync(string id)
        {
            var user = await _userManager.FindByIdAsync(id);
            return user != null && user.TenantId == _tenant.TenantId ? user : null;
        }

        private async Task<List<string>> ResolveRoleNamesAsync(IEnumerable<string>? roleIds)
        {
            var names = new List<string>();
            foreach (var roleId in (roleIds ?? Enumerable.Empty<string>()).Distinct())
            {
                var role = await _roleManager.FindByIdAsync(roleId);
                if (role?.Name != null) names.Add(role.Name);
            }
            return names;
        }

        private ObjectResult DatabaseRolePlatformAdminOnly() =>
            StatusCode(StatusCodes.Status403Forbidden, new { error = $"Only a platform admin can grant or remove the {DatabaseAdministratorRole} role." });

        private ObjectResult PlatformAdminOnly() =>
            StatusCode(StatusCodes.Status403Forbidden, new { error = "Only a platform admin can change a platform admin's account." });

        // The prefilled temporary password is exempt from the password rules, but only while it has to be changed.
        private static bool IsDefaultTemporary(string? password, bool mustChange) => mustChange && password == TemporaryPassword.Default;

        private static string Describe(IdentityResult result) =>
            string.Join(" ", result.Errors.Select(e => e.Description));
    }
}
