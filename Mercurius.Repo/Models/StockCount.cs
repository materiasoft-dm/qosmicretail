using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

/// <summary>
/// A month's stock count (Inventory → Monthly Stock Count), one per tenant per month. Staff add
/// counts while it is a Draft and can come back to it any time; someone submits it for approval;
/// a user with the approve permission (e.g. a "Store Owner" role) approves it, and only then are the
/// differences applied to stock as adjustments, or sends it back to Draft with a note.
/// </summary>
public class StockCountSheet : ITenantScoped, IVersioned
{
    public const string Draft = "Draft";
    public const string Submitted = "Submitted";
    public const string Approved = "Approved";

    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    public int Version { get; set; }

    /// <summary>The month counted, "yyyy-MM".</summary>
    [Required]
    [StringLength(7)]
    public string Period { get; set; } = "";

    [Required]
    [StringLength(20)]
    public string Status { get; set; } = Draft;

    public int LocationId { get; set; }

    public DateTime CreatedDate { get; set; }
    public Guid CreatedBy { get; set; }

    public DateTime? SubmittedAt { get; set; }
    public Guid? SubmittedBy { get; set; }

    /// <summary>When it was last approved or sent back, by whom, and the note left.</summary>
    public DateTime? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public string? ReviewNote { get; set; }

    public virtual ICollection<StockCount> Lines { get; set; } = new List<StockCount>();
}

/// <summary>
/// One item's count on a <see cref="StockCountSheet"/>. Entering it again replaces it. The system's
/// stock is noted when the count is saved, so the difference is what was missing (or extra) at the
/// time of counting: sales made between counting and approval move both the shelf and the system,
/// and don't change it. On approval the difference becomes an <see cref="Adjustment"/>.
/// </summary>
public class StockCount : ITenantScoped
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    public int SheetId { get; set; }

    public int ProductId { get; set; }

    /// <summary>What was found on the shelf.</summary>
    public decimal CountedQuantity { get; set; }

    /// <summary>The system's stock when the count was saved.</summary>
    public decimal SystemQuantity { get; set; }

    /// <summary>Counted minus system: positive = more on the shelf, negative = missing.</summary>
    public decimal Difference { get; set; }

    /// <summary>The adjustment that applied the difference on approval; null when it matched or before approval.</summary>
    public int? AdjustmentId { get; set; }

    public string? Note { get; set; }

    /// <summary>When it was counted (device clock, UTC).</summary>
    public DateTime CountedAt { get; set; }

    public Guid CountedBy { get; set; }

    /// <summary>When the server last saved it (UTC).</summary>
    public DateTime UpdatedDate { get; set; }

    public virtual StockCountSheet Sheet { get; set; } = null!;
}
