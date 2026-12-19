using System;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

/// <summary>
/// How a supplier's delivery receipts name one of our products ("Cetirizine HCl 10mg tab" from that supplier
/// means our "Cetirizine Hydrochloride 10mg Tablet"). Learned when staff save a received shipment whose lines
/// came from a receipt photo; the receipt reader matches these wordings first and shows the AI the supplier's
/// examples. Edited under Settings → Receipt names.
/// </summary>
public class ReceiptName : ITenantScoped
{
    public int Id { get; set; }
    public int TenantId { get; set; }

    /// <summary>Null: learned from a receipt with no supplier chosen (used for any supplier).</summary>
    public int? SupplierId { get; set; }
    public virtual Supplier? Supplier { get; set; }

    /// <summary>The wording as printed (the item's description, without quantity or price).</summary>
    [Required, StringLength(200)]
    public string ReceiptText { get; set; } = "";

    /// <summary>ReceiptText lower-cased, punctuation dropped, abbreviations spelled out (ReceiptWording.Normalize).</summary>
    [Required, StringLength(250)]
    public string NormalizedText { get; set; } = "";

    public int ProductId { get; set; }
    public virtual Product Product { get; set; } = null!;

    /// <summary>How many saved shipments confirmed this match.</summary>
    public int TimesConfirmed { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime LastConfirmedUtc { get; set; }
    public bool IsActive { get; set; } = true;
}
