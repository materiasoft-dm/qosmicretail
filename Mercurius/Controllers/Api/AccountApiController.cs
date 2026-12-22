using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Account;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // The signed-in user's own account: the app-shell profile (tenant, branch, branches), switching
    // branch, and their personal settings (name, phone, password).
    [ApiController]
    [Route("api/account")]
    public class AccountApiController : ControllerBase
    {
        private readonly UserManager<MercuriusUser> _userManager;
        private readonly SignInManager<MercuriusUser> _signInManager;
        private readonly IUnitOfWork _unitOfWork;
        private readonly CurrentUserProfileService _profiles;
        private readonly Mercurius.Services.Auditing.IAuditLogger _auditLogger;
        private readonly SavedSignIns _savedSignIns;
        private readonly StaffPhotos _photos;

        public AccountApiController(UserManager<MercuriusUser> userManager, SignInManager<MercuriusUser> signInManager,
            IUnitOfWork unitOfWork, CurrentUserProfileService profiles, Mercurius.Services.Auditing.IAuditLogger auditLogger,
            SavedSignIns savedSignIns, StaffPhotos photos)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _unitOfWork = unitOfWork;
            _profiles = profiles;
            _auditLogger = auditLogger;
            _savedSignIns = savedSignIns;
            _photos = photos;
        }

        // No [Authorize]: an anonymous caller gets IsAuthenticated = false rather than a 401.
        [HttpGet("me")]
        public async Task<ActionResult<CurrentUserDto>> Me(CancellationToken ct = default) =>
            Ok(await _profiles.GetAsync(User, ct));

        // Makes the chosen branch the one this user works in (the old LocationSelector.SetLocation).
        [HttpPost("branch")]
        [Authorize]
        public async Task<IActionResult> SwitchBranch(SwitchBranchRequest request, CancellationToken ct = default)
        {
            // Query<Location>() is tenant-filtered, so another tenant's branch simply isn't found.
            var target = _unitOfWork.Query<Location>().FirstOrDefault(l => l.Id == request.LocationId);
            if (target == null) return Forbid();

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
            var repo = _unitOfWork.Repository<UserCurrentLocation>();
            var existing = (await repo.FindAsync(c => c.UserId == userId, ct)).FirstOrDefault();
            if (existing == null)
            {
                await repo.AddAsync(new UserCurrentLocation { UserId = userId, LocationId = target.Id }, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }
            else if (existing.LocationId != target.Id)
            {
                existing.LocationId = target.Id;
                await repo.UpdateAsync(existing, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }
            return Ok(new BranchOptionDto { Id = target.Id, Name = target.Name ?? string.Empty });
        }

        [HttpGet("profile")]
        [Authorize]
        public async Task<ActionResult<AccountProfileDto>> GetProfile()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();
            return Ok(new AccountProfileDto
            {
                Email = user.GetSignInName(),
                FirstName = user.FirstName,
                LastName = user.LastName,
                PhoneNumber = user.PhoneNumber,
                PhotoUrl = StaffPhotos.Url(user),
                HasPin = user.PinHash != null
            });
        }

        [HttpPut("profile")]
        [Authorize]
        public async Task<IActionResult> UpdateProfile(UpdateAccountProfileRequest request)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();
            if (string.IsNullOrWhiteSpace(request.FirstName))
            {
                return BadRequest(new { error = "First name is required." });
            }

            user.FirstName = request.FirstName.Trim();
            user.LastName = (request.LastName ?? string.Empty).Trim();
            user.PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
            var result = await _userManager.UpdateAsync(user);
            if (!result.Succeeded) return BadRequest(new { error = string.Join(" ", result.Errors.Select(e => e.Description)) });

            // The display name travels in the sign-in cookie; reissue it so the change shows now.
            await _signInManager.RefreshSignInAsync(user);
            return Ok();
        }

        [HttpPost("change-password")]
        [Authorize]
        public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();

            if (request.NewPassword == request.CurrentPassword)
            {
                return BadRequest(new { error = "Choose a new password, different from the current one." });
            }
            // Saved by ChangePasswordAsync together with the new password, and only if it succeeds.
            var wasTemporary = user.MustChangePassword;
            user.MustChangePassword = false;
            var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            if (!result.Succeeded)
            {
                user.MustChangePassword = wasTemporary;
                return BadRequest(new { error = string.Join(" ", result.Errors.Select(e => e.Description)) });
            }

            // Changing the password rotates the security stamp; reissue this browser's cookie so the
            // user stays signed in here (other sessions are signed out when the stamp is next checked).
            await _signInManager.RefreshSignInAsync(user);
            _savedSignIns.RefreshIfSaved(HttpContext, user);
            await _auditLogger.LogAsync(Mercurius.Services.Auditing.AuditActions.PasswordChanged, $"Changed own password: {user.GetSignInName()}");
            return Ok();
        }

        // Turns PIN sign-in on, or changes the PIN. Asks for the password, so someone who walks up to a
        // till left signed in can't set one for themselves; wrong ones count towards the usual lockout.
        [HttpPost("pin")]
        [Authorize]
        public async Task<IActionResult> SetPin(SetPinRequest request)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();
            if (PinRules.Problem(request.Pin) is { } problem) return BadRequest(new { error = problem });

            var password = await _signInManager.CheckPasswordSignInAsync(user, request.CurrentPassword ?? string.Empty, lockoutOnFailure: true);
            if (!password.Succeeded)
            {
                return BadRequest(new { error = password.IsLockedOut
                    ? "Too many wrong passwords. Try again in 15 minutes."
                    : "That isn't your current password." });
            }

            var result = await _savedSignIns.SetPinAsync(user, request.Pin);
            if (!result.Succeeded) return BadRequest(new { error = string.Join(" ", result.Errors.Select(e => e.Description)) });
            await _auditLogger.LogAsync(Mercurius.Services.Auditing.AuditActions.PinChanged, $"Set own sign-in PIN: {user.GetSignInName()}");
            return Ok();
        }

        [HttpDelete("pin")]
        [Authorize]
        public async Task<IActionResult> RemovePin()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();
            var result = await _savedSignIns.SetPinAsync(user, null);
            if (!result.Succeeded) return BadRequest(new { error = string.Join(" ", result.Errors.Select(e => e.Description)) });
            await _auditLogger.LogAsync(Mercurius.Services.Auditing.AuditActions.PinChanged, $"Turned off own sign-in PIN: {user.GetSignInName()}");
            return Ok();
        }

        [HttpPost("photo")]
        [Authorize]
        [RequestSizeLimit(StaffPhotos.MaxBytes + 64 * 1024)]
        public async Task<ActionResult<UserPhotoDto>> UploadPhoto(Microsoft.AspNetCore.Http.IFormFile? file, CancellationToken ct)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();
            var error = await _photos.SaveAsync(user, file, ct);
            return error != null ? BadRequest(new { error }) : Ok(new UserPhotoDto { PhotoUrl = StaffPhotos.Url(user) });
        }

        [HttpDelete("photo")]
        [Authorize]
        public async Task<ActionResult<UserPhotoDto>> RemovePhoto()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();
            var error = await _photos.RemoveAsync(user);
            return error != null ? BadRequest(new { error }) : Ok(new UserPhotoDto());
        }
    }
}
