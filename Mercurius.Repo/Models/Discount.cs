using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

// A discount the business offers (Settings → Discounts), shared by its branches. Never deleted,
// only deactivated.
public class Discount : ITenantScoped, IVersioned
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    // Concurrency token — see IVersioned. Also sent to the edit form, so two people editing the
    // same discount can't overwrite each other.
    public int Version { get; set; }

    [Required]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    // True: Value is a percentage of the price (20 = 20%). False: Value is a peso amount.
    public bool IsPercentage { get; set; }

    public decimal Value { get; set; }

    public bool IsActive { get; set; } = true;
}
