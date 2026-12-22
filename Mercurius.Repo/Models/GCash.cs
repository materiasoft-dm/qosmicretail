using System;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

// Something about the GCash wallet or the cash drawer that isn't on a receipt: money added or taken out, or
// what was really there when someone checked (GCashEntryKinds). One wallet and one drawer per branch. Sales, cash-ins and cash-outs aren't copied
// here: GCashLedger reads them from the receipts. Cancelling one sets IsActive = false: it stops counting and stays on the page.
public class GCashEntry : ITenantScoped
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    // Chosen by the device, so a resend is recorded once.
    public Guid SyncId { get; set; }

    public int LocationId { get; set; }

    // GCashAccounts: the wallet or the drawer.
    [Required]
    [StringLength(20)]
    public string Account { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Kind { get; set; } = string.Empty;

    // Always positive; for a Check it is the balance itself.
    public decimal Amount { get; set; }

    // A top-up with money from the other account, which goes down by the same amount.
    public bool FromOther { get; set; }

    // When it happened (UTC), which can be before CreatedDate when it was saved offline.
    public DateTime EntryDate { get; set; }

    [StringLength(200)]
    public string? Note { get; set; }

    public DateTime CreatedDate { get; set; }

    public Guid CreatedBy { get; set; }

    public bool IsActive { get; set; } = true;

    public Guid? CancelledBy { get; set; }

    public DateTime? CancelledDate { get; set; }
}

// The fee for a cash-in or cash-out of up to UpTo pesos. Shared by the business's branches.
public class GCashFeeBracket : ITenantScoped
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    public decimal UpTo { get; set; }

    public decimal Fee { get; set; }
}
