using System;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models
{
    // The outermost data boundary — see MULTITENANCY_ARCHITECTURE.md. A tenant owns one or more
    // Locations (branches, switchable via the existing UserCurrentLocation flow) and every
    // ITenantScoped row belongs to exactly one Tenant, enforced by a global EF Core query filter
    // (see MercuriusDbContext.OnModelCreating) rather than per-controller checks.
    public class Tenant
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string Name { get; set; }

        // The business's own details (shown and edited on the Tenants page). Optional.
        [StringLength(500)]
        public string? Address { get; set; }

        [StringLength(50)]
        public string? ContactNumber { get; set; }

        // What kind of shop it is (a Mercurius.Shared BusinessTypes key): wording, what is shown and the
        // categories it started with. Set by the platform admin.
        [Required]
        [StringLength(30)]
        public string BusinessType { get; set; } = "pharmacy";

        // Batch numbers and expiry dates are shown. Batches themselves are always kept (FIFO cost and price);
        // off only hides these two details.
        public bool TracksExpiry { get; set; } = true;

        // First half of its staff's "business\username" sign-in ("pnbmexico"), lower case and unique across
        // the system. Null: its staff sign in with emails only. See Mercurius.Shared SignInNames.
        [StringLength(30)]
        public string? SignInName { get; set; }

        // Background of its "Choose your own password" screen: a WelcomeBackgrounds key (Mercurius.Shared).
        // Null: the default. The photo is a file name in this business's ProductImageStore folder.
        [StringLength(50)]
        public string? WelcomeBackground { get; set; }

        [StringLength(100)]
        public string? WelcomePhotoFilename { get; set; }

        // VAT already inside its prices, in percent, and whether to show it (Mercurius.Shared Vat). Display
        // only: it's worked out from what was charged, never added to it.
        public decimal VatRate { get; set; } = 12m;
        public bool ShowVat { get; set; } = true;

        public bool IsActive { get; set; } = true;

        public DateTime CreatedDate { get; set; }
    }
}
