using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

public partial class Adjustment : ITenantScoped
{
    [Key]
    public int Id { get; set; }

    public int TenantId { get; set; }
public DateTime AdjustmentDate { get; set; }

    public int ReasonId { get; set; }

    public decimal Quantity { get; set; }

    public Guid CreatedBy { get; set; }
public DateTime CreatedDate { get; set; }

    public Guid? UpdatedBy { get; set; }
public DateTime? UpdatedDate { get; set; }

    public int ProductId { get; set; }
public string Note { get; set; }

    public int LocationId { get; set; }

    public bool IsActive { get; set; }
public string Filenames { get; set; }

    // Set only when this adjustment was auto-created by refunding a sold item back into stock
    // (see InvoicesApiController.CreateRefund) — null for ordinary manual adjustments. Lets the
    // Adjustments list link back to the refund that created the entry.
    public int? InvoiceItemRefundId { get; set; }

    // The delivery that added this stock, once someone has recorded it (AddedStock): staff type deliveries into Loyverse,
    // and the sync can only bring them here as an adjustment. The delivery is shown in its place; the stock isn't touched again.
    public int? ShipmentArrivalId { get; set; }

    // Someone said that this stock didn't come with a delivery (a recount, for example), so it is no longer offered as one.
    public bool NotADelivery { get; set; }
public virtual Product Product { get; set; }
public virtual AdjustmentReason Reason { get; set; }
public virtual InvoiceItemRefund? InvoiceItemRefund { get; set; }
public virtual ShipmentArrival? ShipmentArrival { get; set; }
}
