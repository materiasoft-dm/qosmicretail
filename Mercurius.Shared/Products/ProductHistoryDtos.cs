using System;
using System.Collections.Generic;

namespace Mercurius.Shared.Products
{
    // The item page's History tab: everything that happened to one product, newest first.
    // Built by ProductHistoryService from the records that already exist (sales lines, refund lines,
    // adjustments, received shipments, purchase orders, manual batches and the audit trail's edits);
    // nothing extra is stored for it.
    public static class ProductHistoryKinds
    {
        public const string Sale = "sale";
        public const string Refund = "refund";
        public const string Adjustment = "adjustment";
        public const string Received = "received";
        public const string PurchaseOrder = "po";
        public const string Batch = "batch";
        public const string Edit = "edit";

        public static readonly string[] All = { Sale, Refund, Adjustment, Received, PurchaseOrder, Batch, Edit };
    }

    public class ProductHistoryDto
    {
        public List<ProductHistoryEventDto> Events { get; set; } = new();
        // How many events match the filters (all pages).
        public int Total { get; set; }
        // Events of each kind in the date range, whatever kinds are selected (for the filter chips).
        public Dictionary<string, int> Counts { get; set; } = new();
    }

    public class ProductHistoryEventDto
    {
        public string Kind { get; set; } = "";
        public DateTime DateUtc { get; set; }
        // "Sold", "Refunded", "Stock adjusted: Damaged", "Received from Acme", "Item edited", ...
        public string Title { get; set; } = "";
        // A short second line: invoice number, supplier, reason, the fields that changed, ...
        public string? Detail { get; set; }
        // Free text someone wrote (adjustment note, refund remarks, PO notes).
        public string? Note { get; set; }
        // What it did to the shelf, signed (+ in, − out). Null when it doesn't move stock (a PO, an edit).
        public decimal? StockChange { get; set; }
        // Quantity on the record when it isn't a stock movement (ordered on a PO).
        public decimal? Quantity { get; set; }
        // Money involved: what the customer paid for a sale line, what was given back on a refund,
        // unit cost on a delivery (only for users who may see costs).
        public decimal? Amount { get; set; }
        public string? AmountLabel { get; set; }
        // In-app link to the record ("invoices/12", "purchase-orders/3", ...), relative.
        public string? Link { get; set; }
        // A delivery, for someone who may open it. Not in Link: apps from before it had a page of its own would find nothing there.
        public int? ShipmentId { get; set; }
        public string? Reference { get; set; }
        public string? By { get; set; }
        // Who approved a stock change that staff asked for.
        public string? ApprovedBy { get; set; }
        // Shown dimmed with this tag, e.g. "Cancelled" for a cancelled sale.
        public string? Tag { get; set; }
        // Field changes for an edit ("Sale price: 12.00 → 13.50").
        public List<string> Changes { get; set; } = new();
    }
}
