using System;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

// A stock change asked for with "Adjust stock" on a product's page, by someone who can't change the stock themselves. It waits under
// Stock Approvals; approving it writes the Adjustment that moves the stock. What is kept is the difference, not the new stock, so what is
// sold while it waits doesn't distort it.
public class StockChange : ITenantScoped, IVersioned
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    public int Version { get; set; }

    public int ProductId { get; set; }

    public int LocationId { get; set; }

    public int ReasonId { get; set; }

    // StockChangeStatus: Waiting, Approved, Declined or Withdrawn.
    [Required]
    [StringLength(20)]
    public string Status { get; set; } = string.Empty;

    // Above zero adds stock, below takes it off.
    public decimal Difference { get; set; }

    // The stock the person saw when they asked.
    public decimal StockSeen { get; set; }

    [StringLength(500)]
    public string? Note { get; set; }

    // When it was entered (UTC), which can be before the server got it when it was saved offline.
    public DateTime RequestedAt { get; set; }

    public Guid RequestedBy { get; set; }

    // When it was approved, declined or withdrawn, and by whom.
    public DateTime? DecidedAt { get; set; }

    public Guid? DecidedBy { get; set; }

    // Why it was declined.
    [StringLength(500)]
    public string? DecisionNote { get; set; }

    // What approving it wrote.
    public int? AdjustmentId { get; set; }

    public virtual Product Product { get; set; } = null!;

    public virtual AdjustmentReason Reason { get; set; } = null!;
}
