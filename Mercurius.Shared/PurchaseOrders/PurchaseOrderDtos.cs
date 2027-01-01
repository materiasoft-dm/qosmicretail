namespace Mercurius.Shared.PurchaseOrders
{
    public class PurchaseOrderListItemDto
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public string SupplierName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime OrderDate { get; set; }
        // Whether the caller may change it now (pending or draft, with the edit permission, or their own draft).
        public bool CanEdit { get; set; }
    }

    // A draft the caller may add to (the dashboard's quick add).
    public class PurchaseOrderDraftDto
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public int ItemCount { get; set; }
    }

    public class CreatePurchaseOrderLineRequest
    {
        public int ProductId { get; set; }
        public decimal Quantity { get; set; }
        public decimal? EstimatedUnitCost { get; set; }
    }

    public class CreatePurchaseOrderRequest
    {
        // Saved to finish later: may have no items or no quantities yet, and can't be approved or received.
        public bool Draft { get; set; }
        public int SupplierId { get; set; }
        public string? Notes { get; set; }
        public List<CreatePurchaseOrderLineRequest> Lines { get; set; } = new();
    }

    // Only allowed while the order is a Draft or still PendingApproval: editing after approval would change
    // what was approved. Lines replace the order's existing lines wholesale.
    public class UpdatePurchaseOrderRequest
    {
        // True keeps a draft a draft; false sends it for approval.
        public bool Draft { get; set; }
        public int SupplierId { get; set; }
        public string? Notes { get; set; }
        public List<CreatePurchaseOrderLineRequest> Lines { get; set; } = new();
    }

    public class PurchaseOrderLineDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        // Null when none was entered, and always for someone who may not see costs: CostAccess.
        public decimal? EstimatedUnitCost { get; set; }
        public decimal? ReceivedQuantity { get; set; }
    }

    public class PurchaseOrderDetailDto
    {
        public bool CanEdit { get; set; }
        public int Id { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime OrderDate { get; set; }
        public DateTime? ApprovedDate { get; set; }
        public DateTime? SentDate { get; set; }
        public string? Notes { get; set; }
        // A delivery that was recorded from stock added in Loyverse, which can be undone.
        public bool FromAddedStock { get; set; }
        public List<PurchaseOrderLineDto> Items { get; set; } = new();
        // What was recorded against it, oldest first. Empty for someone who may not open a shipment.
        public List<PurchaseOrderShipmentDto> Shipments { get; set; } = new();
    }

    public class PurchaseOrderShipmentDto
    {
        public int Id { get; set; }
        public DateTime Date { get; set; }
        public string StatusName { get; set; } = string.Empty;
    }
}
