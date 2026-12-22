using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Account;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    public enum PinResult { Succeeded, WrongPin, PasswordNeeded, LockedOut, NotAllowed }

    /// <summary>
    /// The saved-users sign-in screen and PINs. A device keeps, encrypted, who has signed in on it WITH
    /// THEIR PASSWORD: the web in an HttpOnly cookie, the installable app as one token per person. A PIN
    /// is short, so it is only ever accepted together with that proof: knowing someone's PIN is no use
    /// on another device. The proof also carries the user's security stamp, so once the password is
    /// changed or reset, each device needs the new password once before the PIN works there again.
    /// </summary>
    public sealed class SavedSignIns
    {
        public const string CookieName = ".Mercurius.SavedUsers";
        private const int MaxUsers = 12;
        private static readonly TimeSpan KeepFor = TimeSpan.FromDays(180);

        // Short names: the cookie travels with every request. T = last sign-in here (unix seconds).
        public sealed record Entry(string U, string S, bool K, long T);

        private readonly MercuriusDbContext _db;
        private readonly UserManager<MercuriusUser> _users;
        private readonly TenantStatus _tenantStatus;
        private readonly ProductImageStore _images;
        private readonly IDataProtector _proofs;
        private readonly IDataProtector _pins;

        public SavedSignIns(MercuriusDbContext db, UserManager<MercuriusUser> users, TenantStatus tenantStatus,
            ProductImageStore images, IDataProtectionProvider protection)
        {
            _db = db;
            _users = users;
            _tenantStatus = tenantStatus;
            _images = images;
            _proofs = protection.CreateProtector("Mercurius.SavedSignIns.v1");
            _pins = protection.CreateProtector("Mercurius.Pin.v1");
        }

        // ---- the web's cookie ----

        public List<Entry> Read(HttpContext context) => Unprotect(context.Request.Cookies[CookieName]);

        /// <param name="keepSignedIn">Their "Keep me signed in" choice, used again for the next sign-in from their picture.</param>
        public void Remember(HttpContext context, MercuriusUser user, bool keepSignedIn)
        {
            var entries = Read(context).Where(e => e.U != user.Id).Prepend(NewEntry(user, keepSignedIn))
                .OrderByDescending(e => e.T).Take(MaxUsers).ToList();
            Write(context, entries);
        }

        public void Forget(HttpContext context, string userId) =>
            Write(context, Read(context).Where(e => e.U != userId).ToList());

        /// <summary>After someone changed their own password in this browser: keeps their PIN working here.</summary>
        public void RefreshIfSaved(HttpContext context, MercuriusUser user)
        {
            var saved = Read(context).FirstOrDefault(e => e.U == user.Id);
            if (saved != null) Remember(context, user, saved.K);
        }

        private void Write(HttpContext context, List<Entry> entries)
        {
            var options = new CookieOptions
            {
                HttpOnly = true,
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
                Path = "/",
                MaxAge = KeepFor
            };
            if (entries.Count == 0) context.Response.Cookies.Delete(CookieName, options);
            else context.Response.Cookies.Append(CookieName, Protect(entries), options);
        }

        // ---- the app's tokens ----

        public string TokenFor(MercuriusUser user) => Protect(new List<Entry> { NewEntry(user, true) });

        public Entry? ReadToken(string? token) => Unprotect(token) is [var only] ? only : null;

        // ---- both ----

        /// <summary>Who to show, by name. People deactivated or removed since are left out.</summary>
        public async Task<List<SavedUserDto>> DescribeAsync(IReadOnlyCollection<Entry> entries, CancellationToken ct = default)
        {
            if (entries.Count == 0) return new();
            var ids = entries.Select(e => e.U).ToList();
            var users = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.IsActive).ToListAsync(ct);
            var tenantIds = users.Select(u => u.TenantId).Distinct().ToList();
            var businesses = await _db.Tenants.AsNoTracking().Where(t => tenantIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);

            var result = new List<SavedUserDto>();
            foreach (var user in users)
            {
                var entry = entries.First(e => e.U == user.Id);
                result.Add(new SavedUserDto
                {
                    UserId = user.Id,
                    Name = $"{user.FirstName} {user.LastName}".Trim() is { Length: > 0 } name ? name : user.GetSignInName(),
                    SignInName = user.GetSignInName(),
                    BusinessName = businesses.GetValueOrDefault(user.TenantId),
                    HasPin = user.PinHash != null,
                    PinReady = PinReady(user, entry),
                    Photo = await PhotoAsync(user, ct)
                });
            }
            return result.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// Checks a PIN for someone saved on this device. Each try is counted before it is checked, so
        /// many at once can't get past the limit; after <see cref="PinRules.MaxFailures"/> wrong ones only
        /// the password works (MercuriusSignInManager clears the count when it's right).
        /// </summary>
        public async Task<(PinResult Result, MercuriusUser? User, int TriesLeft)> CheckPinAsync(Entry? entry, string? pin)
        {
            var user = entry == null ? null : await _users.FindByIdAsync(entry.U);
            if (user == null || !PinReady(user, entry!)) return (PinResult.PasswordNeeded, user, 0);
            if (await _users.IsLockedOutAsync(user)) return (PinResult.LockedOut, user, 0);

            var mine = _db.Users.Where(u => u.Id == user.Id);
            var counted = await mine.Where(u => u.PinFailedCount < PinRules.MaxFailures)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.PinFailedCount, u => u.PinFailedCount + 1));
            if (counted == 0) return (PinResult.PasswordNeeded, user, 0);

            if (!PinMatches(user, pin))
            {
                var failures = await mine.Select(u => u.PinFailedCount).FirstAsync();
                return (PinResult.WrongPin, user, Math.Max(0, PinRules.MaxFailures - failures));
            }

            await mine.ExecuteUpdateAsync(s => s.SetProperty(u => u.PinFailedCount, 0));
            // As with a password, only said once the PIN was right.
            return user.IsActive && await _tenantStatus.IsActiveAsync(user.TenantId)
                ? (PinResult.Succeeded, user, PinRules.MaxFailures)
                : (PinResult.NotAllowed, user, 0);
        }

        /// <summary>Sets the PIN (null turns it off); the caller has checked the rules and the password.</summary>
        public Task<IdentityResult> SetPinAsync(MercuriusUser user, string? pin)
        {
            // Hashed like a password, then encrypted: a few digits could be worked out from the hash
            // alone by anyone who got hold of a copy of the database.
            user.PinHash = pin == null ? null : _pins.Protect(_users.PasswordHasher.HashPassword(user, pin));
            user.PinFailedCount = 0;
            return _users.UpdateAsync(user);
        }

        private bool PinMatches(MercuriusUser user, string? pin)
        {
            if (string.IsNullOrEmpty(pin) || user.PinHash == null) return false;
            try
            {
                return _users.PasswordHasher.VerifyHashedPassword(user, _pins.Unprotect(user.PinHash), pin) != PasswordVerificationResult.Failed;
            }
            catch (CryptographicException)
            {
                return false;   // the server's keys were replaced: they set a new PIN
            }
        }

        private static bool PinReady(MercuriusUser user, Entry entry) =>
            user.PinHash != null && user.PinFailedCount < PinRules.MaxFailures && entry.S == StampOf(user);

        private async Task<string?> PhotoAsync(MercuriusUser user, CancellationToken ct)
        {
            var path = user.PhotoFilename == null ? null : _images.Find(user.TenantId, user.PhotoFilename);
            if (path == null) return null;
            var type = Path.GetExtension(path).ToLowerInvariant() switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" };
            return $"data:{type};base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct))}";
        }

        private static Entry NewEntry(MercuriusUser user, bool keep) =>
            new(user.Id, StampOf(user), keep, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        private static string StampOf(MercuriusUser user) =>
            Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(user.SecurityStamp ?? string.Empty)), 0, 12);

        private string Protect(List<Entry> entries) => _proofs.Protect(JsonSerializer.Serialize(entries));

        private List<Entry> Unprotect(string? value)
        {
            if (string.IsNullOrEmpty(value)) return new();
            try
            {
                return JsonSerializer.Deserialize<List<Entry>>(_proofs.Unprotect(value)) ?? new();
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
            {
                return new();   // tampered with, or from before the server's keys were replaced
            }
        }
    }
}
