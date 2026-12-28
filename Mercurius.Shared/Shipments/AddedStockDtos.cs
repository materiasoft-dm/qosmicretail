namespace Mercurius.Shared.Shipments
{
    /// <summary>
    /// Stock that went up in Loyverse and came here as an adjustment. Staff type deliveries in there, so most of it is one: someone checks it
    /// and records it as the order and shipment it was.
    /// </summary>
    public class AddedStockDto
    {
        public int Id { get; set; }
        /// <summary>When it was typed in, in the shop's own time.</summary>
        public DateTime AddedAt { get; set; }
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        /// <summary>What the item costs now, since Loyverse doesn't say what was paid. Null for someone who may not see costs.</summary>
        public decimal? UnitCost { get; set; }
        /// <summary>Where it is usually bought.</summary>
        public int? SupplierId { get; set; }
    }

    public class AddedStockSummaryDto
    {
        /// <summary>Loyverse keeps the stock, so what is received here is taken off again by the next sync.</summary>
        public bool Connected { get; set; }
        public int ToCheck { get; set; }
    }

    public class RecordDeliveryRequest
    {
        /// <summary>Picked once per delivery, so sending it twice can't record it twice.</summary>
        public Guid SyncId { get; set; }
        public int SupplierId { get; set; }
        /// <summary>The order that it was the delivery of. Null: nobody made one here, so it is made now.</summary>
        public int? PurchaseOrderId { get; set; }
        public DateOnly DeliveredOn { get; set; }
        public int? UtcOffsetMinutes { get; set; }
        public string? ReceiptNumber { get; set; }
        public List<DeliveredItemRequest> Items { get; set; } = new();
    }

    public class DeliveredItemRequest
    {
        /// <summary>AddedStockDto.Id.</summary>
        public int AddedStockId { get; set; }
        /// <summary>What was delivered. Usually, but not always, what was typed into Loyverse.</summary>
        public decimal Quantity { get; set; }
        /// <summary>Null: what the item costs now.</summary>
        public decimal? UnitCost { get; set; }
    }

    /// <summary>The purchase order a delivery was recorded as.</summary>
    public class RecordedDeliveryDto
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
    }

    public class SetAsideAddedStockRequest
    {
        public List<int> Ids { get; set; } = new();
        /// <summary>True: it didn't come with a delivery. False: it may have after all.</summary>
        public bool NotADelivery { get; set; }
    }
}
