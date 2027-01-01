using System;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

public class MedicineBatch : ITenantScoped, IVersioned
{
    // ExpiryDate is required, but plenty of stock (baby care, beverages) doesn't expire. Such a batch
    // is stored with this date, which no expiry alert ever reaches, and shown as "No expiry".
    public static readonly DateTime NoExpiry = new(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc);

    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    // Concurrency token — see IVersioned.
    public int Version { get; set; }

    [Required]
    public int ProductId { get; set; }

    [Required]
    public string BatchNumber { get; set; } = "";

    [Required]
    public DateTime ExpiryDate { get; set; }

    public DateTime ReceivedDate { get; set; }

    public decimal UnitCost { get; set; }

    // The sale price locked in for this specific batch. A new shipment at a different price is
    // just a new batch — it doesn't affect what's charged until FIFO consumption reaches it.
    public decimal UnitSalePrice { get; set; }

    public decimal InitialQuantity { get; set; }

    public decimal RemainingQuantity { get; set; }

    // The shipment it came with (ShipmentArrival). Null: added by hand, or received before this was kept.
    public int? StockReceiptId { get; set; }

    public bool IsActive { get; set; } = true;

    public virtual Product Product { get; set; } = null!;
}
