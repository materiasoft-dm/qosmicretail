using Mercurius.Repo.IdentityModel;
using Mercurius.Services.Auditing;

namespace Mercurius.Services
{
    /// <summary>What a PIN sign-in says and records, the same for the web page and the app's API.</summary>
    public static class PinSignInAudit
    {
        public static string Message(PinResult result, int triesLeft) => result switch
        {
            PinResult.WrongPin when triesLeft > 0 => $"That PIN isn't right. {triesLeft} {(triesLeft == 1 ? "try" : "tries")} left.",
            PinResult.WrongPin => "Too many wrong PINs. Sign in with your password; after that your PIN works again.",
            PinResult.LockedOut => "Too many failed sign-in attempts. Try again in 15 minutes.",
            _ => "Sign in with your password this time; after that your PIN works again."
        };

        /// <param name="where">"web app", "Windows app" ...</param>
        public static async Task LogAsync(IAuditLogger audit, PinResult result, MercuriusUser? user, int triesLeft, string where, string channel)
        {
            if (user == null) return;   // not a device we know: no one to record it against
            var who = user.GetSignInName();
            var (action, summary) = result switch
            {
                PinResult.Succeeded => (AuditActions.LoginSucceeded, $"Signed in to the {where} with a PIN as {who}"),
                PinResult.WrongPin when triesLeft == 0 => (AuditActions.LockedOut, $"PIN blocked after too many wrong tries, password needed ({where}): {who}"),
                PinResult.LockedOut => (AuditActions.LockedOut, $"PIN sign-in to the {where} blocked, account locked out: {who}"),
                PinResult.NotAllowed => (AuditActions.LoginFailed, $"PIN sign-in to the {where} refused, account deactivated or business suspended: {who}"),
                _ => (AuditActions.LoginFailed, $"Failed PIN sign-in to the {where} for {who}")
            };
            await audit.LogAsync(action, summary, new { email = who, channel, method = "PIN" },
                new AuditActor(user.Id, who, user.TenantId), entityType: nameof(MercuriusUser), entityId: user.Id);
        }
    }
}
