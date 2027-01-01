namespace Mercurius.Shared.Shipments
{
    public class ShipmentListItemDto
    {
        public int Id { get; set; }
        public string StatusName { get; set; } = string.Empty;
        public DateTime Date { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public string TrackingNumber { get; set; } = string.Empty;
        public int? PurchaseOrderId { get; set; }
        public string PurchaseOrderNumber { get; set; } = string.Empty;
        // How many units arrived (0 for a shipment recorded as pending, delayed or damaged).
        public decimal UnitsReceived { get; set; }
    }

    // One shipment and what arrived in it (the page /shipments/{id}).
    public class ShipmentDetailDto
    {
        public int Id { get; set; }
        public string StatusName { get; set; } = string.Empty;
        public DateTime Date { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public string LocationName { get; set; } = string.Empty;
        // Empty on shipments received before this was kept.
        public string RecordedBy { get; set; } = string.Empty;
        public string TrackingNumber { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
        public int? PurchaseOrderId { get; set; }
        public string PurchaseOrderNumber { get; set; } = string.Empty;
        // Empty for a shipment recorded as pending, delayed or damaged.
        public List<ShipmentLineDto> Items { get; set; } = new();
    }

    public class ShipmentLineDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        // Null for someone who may not see them.
        public decimal? UnitCost { get; set; }
        public decimal? UnitSalePrice { get; set; }
        // Null when nobody filled them in, and for a business that doesn't keep them.
        public string? BatchNumber { get; set; }
        public DateTime? ExpiryDate { get; set; }
    }

    public class PurchaseOrderOptionDto
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public DateTime OrderDate { get; set; }
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
    }

    // One product that arrived. Receiving a shipment adds Quantity to the product's stock and
    // starts a batch for it at these prices (see StockReceiving).
    public class ShipmentItemRequest
    {
        public int ProductId { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal UnitSalePrice { get; set; }
        // Blank: one is made up from the shipment (SHP-<id>). Expiry blank: the stock doesn't expire.
        public string? BatchNumber { get; set; }
        public DateTime? ExpiryDate { get; set; }
    }

    public class CreateShipmentRequest
    {
        // Picked once per form, so submitting twice can't receive the stock twice.
        public Guid? SyncId { get; set; }
        // When it arrived (UTC; null means now) and its condition: Pending / Received / Delayed / Damaged.
        public DateTime? ArrivalDate { get; set; }
        public int? StatusId { get; set; }
        public int? SupplierId { get; set; }
        public int? PurchaseOrderId { get; set; }
        public string? TrackingNumber { get; set; }
        public string? Notes { get; set; }
        // What arrived. Required when the status is Received, and only allowed then: a shipment that
        // is pending, delayed or damaged hasn't put anything on the shelf.
        public List<ShipmentItemRequest> Items { get; set; } = new();
        // Lines that came from a receipt photo: the wording as printed and the product it was saved as. Saved per
        // supplier (Settings → Receipt names) so the next receipt from them matches that wording first.
        public List<ReceiptMatchRequest> ReceiptMatches { get; set; } = new();
    }

    public class ReceiptMatchRequest
    {
        public string ReceiptText { get; set; } = string.Empty;
        public int ProductId { get; set; }
    }

    // A purchase order line, for filling in what was actually delivered.
    public class ReceivableLineDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal Ordered { get; set; }
        public decimal AlreadyReceived { get; set; }
        public decimal UnitCost { get; set; }
        public decimal UnitSalePrice { get; set; }
    }

    // A product to receive that isn't on a purchase order.
    public class ReceivableProductDto : Mercurius.Shared.Products.IProductChoice
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public string? GenericNotInName { get; set; }
        public decimal UnitCost { get; set; }
        public decimal UnitSalePrice { get; set; }
    }

    // OCR suggestions are drafts for the receiving form only. They never change stock by themselves.
    public class ReceiptScanResponseDto
    {
        public List<ReceiptScanItemDto> Suggestions { get; set; } = new();
        // Just the wording of Unmatched, for older screens.
        public List<string> UnmatchedLines { get; set; } = new();
        // Item lines no product could be matched to (ProductId 0), with what was read from them, for matching by hand.
        public List<ReceiptScanItemDto> Unmatched { get; set; } = new();
        /// <summary>Which model read the photo, e.g. "Claude Haiku 5.5", so models can be compared.</summary>
        public string? ReadBy { get; set; }
    }

    public class ReceiptScanItemDto
    {
        public string ReceiptText { get; set; } = string.Empty;
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal? Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal UnitSalePrice { get; set; }
        // Read from the receipt when printed (Claude reader only).
        public string? BatchNumber { get; set; }
        public DateTime? ExpiryDate { get; set; }
        public decimal MatchConfidence { get; set; }
        // Matched from a wording saved for this supplier (Settings → Receipt names), not guessed.
        public bool FromSavedName { get; set; }
    }

    // Settings → Receipt names.
    public class ReceiptNameDto
    {
        public int Id { get; set; }
        public string ReceiptText { get; set; } = string.Empty;
        public int? SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public int TimesConfirmed { get; set; }
        public DateTime LastConfirmedUtc { get; set; }
    }

    public class SaveReceiptNameRequest
    {
        public string ReceiptText { get; set; } = string.Empty;
        public int? SupplierId { get; set; }
        public int ProductId { get; set; }
    }

    public class ShipmentStatusDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }
}
