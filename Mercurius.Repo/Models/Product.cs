using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Mercurius.Shared.Products;

namespace Mercurius.Repo.Models;

public partial class Product : ITenantScoped, IVersioned
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }

    // Concurrency token — see IVersioned.
    public int Version { get; set; }

    // Raised each time someone edits the product's DETAILS (name, prices, category, ...) — not by
    // sales, adjustments or receiving, which change stock all day long (that's Version). An edit
    // carries the DetailsVersion its author saw (BaseDetailsVersion); if it has moved on, the edit is
    // refused with 409 and what's there now, instead of overwriting someone else's change. That is what
    // makes editing a product offline safe: the queued edit is checked when it's finally sent.
    public int DetailsVersion { get; set; }

    // Stable cross-device identity for offline-first sync with the future mobile app. Generated
    // client-side (or here, server-side) at creation time — independent of the int Id, which is
    // only ever meaningful to whichever database assigned it.
    public Guid SyncId { get; set; } = Guid.NewGuid();

    [Required]
[Display(Name = "SKU")]
public string ProductCode { get; set; }

    // The manufacturer's printed barcode (EAN/UPC etc.), distinct from ProductCode (our own SKU).
    // Scanning it at the mobile POS adds the product to the ticket. Optional — many items have none.
    [StringLength(64)]
    public string? Barcode { get; set; }
public string Description { get; set; }

    public int? ProductCategoryId { get; set; }

    // Where this item is usually bought, when that isn't where the rest of its category comes from. Null: the category's
    // supplier (ProductCategory.SupplierId). Only a starting point for orders: each order and delivery has its own supplier.
    public int? SupplierId { get; set; }
public DateTime CreateDate { get; set; }

    public Guid CreatedBy { get; set; }
public DateTime? UpdatedDate { get; set; }

    public Guid? UpdatedBy { get; set; }

    public bool IsActive { get; set; }
public string Note { get; set; }
public string CustomWarning { get; set; }

    [Required]
public string Name { get; set; }

    // The two parts of a generic's name, "Losartan 50mg" and "Natrasol" (GenericNames). The low stock list counts the brands of one generic
    // together. Null = nobody has said, so it is filled in from the name; "" = somebody emptied it.
    [StringLength(GenericNames.MaxLength)]
    public string? GenericName { get; set; }

    [StringLength(GenericNames.MaxLength)]
    public string? BrandName { get; set; }
public string Model { get; set; }
public decimal? CurrentCostPrice { get; set; }
public decimal? CurrentSalePrice { get; set; }

    // Price per unit on a wholesale order (the Wholesale module). Null = no wholesale price set,
    // in which case a wholesale order falls back to the retail price. Fixed, not batch-tracked:
    // FIFO batches only carry the retail price.
    public decimal? WholesalePrice { get; set; }

    // Set for the items staff ring up for a GCash cash-in, cash-out or its fee (GCashItems). Null = nobody
    // has said, so the Loyverse sync may work it out from the name; 0 = not one.
    public int? GCashKind { get; set; }

    public int? LeadTimeDays { get; set; }

    // CurrentStock + LowStockCount widened from int to decimal (R11) so pharmacy products
    // can carry fractional inventory (10.5 ml vials, partial tablets). Existing integer values
    // round-trip without loss; LiteDB stores both numeric types in the same Bson field shape.
    public decimal CurrentStock { get; set; }

    // From the Loyverse sync, for an item it has none of: when its stock there last moved. Null = it never had any
    // there, or it isn't from Loyverse. Loyverse only gives the last 31 days of sales, but this for any time.
    public DateTime? SoldOutUtc { get; set; }

public string ImageFilename { get; set; }
public decimal MarkUpPercentage { get; set; }

    public decimal LowStockCount { get; set; }

public virtual ICollection<Adjustment> Adjustments { get; set; } = new List<Adjustment>();
public virtual ICollection<InvoiceItem> InvoiceItems { get; set; } = new List<InvoiceItem>();
public virtual ProductCategory ProductCategory { get; set; }
public virtual Supplier? Supplier { get; set; }
public virtual ICollection<ShipmentArrivalItem> ShipmentArrivalItems { get; set; } = new List<ShipmentArrivalItem>();
public virtual ICollection<InvoiceItemRefund> InvoiceItemRefunds { get; set; } = new List<InvoiceItemRefund>();
public virtual ICollection<MedicineBatch> MedicineBatches { get; set; } = new List<MedicineBatch>();
}
