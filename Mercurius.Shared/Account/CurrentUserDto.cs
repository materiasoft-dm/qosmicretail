using System.Text.Json.Serialization;
using Mercurius.Shared.Configuration;

namespace Mercurius.Shared.Account
{
    public class CurrentUserDto
    {
        public bool IsAuthenticated { get; set; }
        public string? UserName { get; set; }
        public string? Email { get; set; }
        public string? FullName { get; set; }
        // Their own picture; null shows initials.
        public string? PhotoUrl { get; set; }
        public List<string> Roles { get; set; } = new();
        public List<string> Pages { get; set; } = new();
        public int TenantId { get; set; }
        public string? TenantName { get; set; }
        // What kind of shop it is, and whether batch numbers and expiry dates are shown (Tenant).
        public string BusinessType { get; set; } = BusinessTypes.Pharmacy;
        public bool TracksExpiry { get; set; } = true;
        [JsonIgnore] public BusinessTypeInfo Business => BusinessTypes.Of(BusinessType);
        // Background of the "Choose your own password" screen (WelcomeBackgrounds), and its photo if it's one.
        public string? WelcomeBackground { get; set; }
        public string? WelcomePhotoUrl { get; set; }
        // May manage tenants (Platform Admin) — a flag on the user, never a role permission.
        public bool IsPlatformAdmin { get; set; }
        // The branch this user is working in (stock, sales and dashboards follow it), and the
        // branches they can switch to.
        public int? CurrentLocationId { get; set; }
        public string? CurrentLocationName { get; set; }
        // Printed on receipts, so the till has them offline too. VatRate is 0 when the business doesn't show VAT.
        public string? CurrentLocationAddress { get; set; }
        public string? CurrentLocationPhone { get; set; }
        public decimal VatRate { get; set; }
        public List<BranchOptionDto> Branches { get; set; } = new();
        // Daily database snapshots exist only on the SQLite provider.
        public bool DatabaseBackupsEnabled { get; set; }
    }

    public class BranchOptionDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class SwitchBranchRequest
    {
        public int LocationId { get; set; }
    }

    // The signed-in user's own editable details (Account settings).
    public class AccountProfileDto
    {
        public string Email { get; set; } = string.Empty;
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? PhoneNumber { get; set; }
        public string? PhotoUrl { get; set; }
        // Signing in with a PIN is on (PinRules).
        public bool HasPin { get; set; }
    }

    public class UpdateAccountProfileRequest
    {
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }
    }

    public class ChangePasswordRequest
    {
        public string CurrentPassword { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
    }
}
