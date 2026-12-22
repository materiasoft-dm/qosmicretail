using Mercurius.Repo.IdentityModel;
using Mercurius.Shared.Account;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Mercurius.Services
{
    /// <summary>
    /// Identity's sign-in manager, plus: a deactivated user (MercuriusUser.IsActive = false) can't
    /// sign in. Both password sign-ins — the web form (PasswordSignInAsync, which calls this) and
    /// the mobile app (Api/AuthController) — go through CheckPasswordSignInAsync, so a deactivated
    /// account gets SignInResult.NotAllowed on both, and so does a user whose business (Tenant) is
    /// suspended.
    ///
    /// The check runs only AFTER the password is verified (unlike CanSignInAsync, which Identity
    /// calls before looking at the password): otherwise anyone who knew an email address could
    /// learn whether that account is deactivated. Existing web sessions end at the next
    /// security-stamp check, since deactivating also changes the stamp (UsersApiController);
    /// existing mobile tokens are checked per request in Program.cs's JwtBearer OnTokenValidated.
    /// </summary>
    public class MercuriusSignInManager : SignInManager<MercuriusUser>
    {
        public MercuriusSignInManager(
            UserManager<MercuriusUser> userManager,
            IHttpContextAccessor contextAccessor,
            IUserClaimsPrincipalFactory<MercuriusUser> claimsFactory,
            IOptions<IdentityOptions> optionsAccessor,
            ILogger<SignInManager<MercuriusUser>> logger,
            IAuthenticationSchemeProvider schemes,
            IUserConfirmation<MercuriusUser> confirmation,
            TenantStatus tenantStatus)
            : base(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
        {
            _tenantStatus = tenantStatus;
        }

        private readonly TenantStatus _tenantStatus;

        public override async Task<SignInResult> CheckPasswordSignInAsync(MercuriusUser user, string password, bool lockoutOnFailure)
        {
            var result = await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
            if (!result.Succeeded) return result;
            // The right password makes a PIN that was tried wrong too often usable again (SavedSignIns).
            if (user.PinFailedCount > 0)
            {
                user.PinFailedCount = 0;
                await UserManager.UpdateAsync(user);
            }
            return !user.IsActive || !await _tenantStatus.IsActiveAsync(user.TenantId) ? SignInResult.NotAllowed : result;
        }

        /// <summary>The account for what was typed at sign-in: an email, or business\username.</summary>
        public async Task<MercuriusUser?> FindUserAsync(string? typed)
        {
            var name = SignInNames.Normalize(typed);
            if (name.Length == 0) return null;
            return (name.Contains('@') ? await UserManager.FindByEmailAsync(name) : null)
                ?? await UserManager.FindByNameAsync(name);
        }

        public override async Task<SignInResult> PasswordSignInAsync(string userName, string password, bool isPersistent, bool lockoutOnFailure)
        {
            var user = await FindUserAsync(userName);
            return user == null ? SignInResult.Failed : await PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
        }

        // What to tell someone refused with NotAllowed (only ever after the right password).
        public async Task<string> NotAllowedMessageAsync(string? typed)
        {
            var user = await FindUserAsync(typed);
            return user != null && user.IsActive && !await _tenantStatus.IsActiveAsync(user.TenantId)
                ? "This business's account is suspended. Contact the Mercurius administrator."
                : "This account has been deactivated. Ask an administrator.";
        }
    }
}
