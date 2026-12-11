using System;
using System.Collections.Generic;

namespace Mercurius.Shared.Reports
{
    // Supplier price comparison (Reports → Supplier prices): one row per product, one price per supplier.
    // There's no supplier price list in Mercurius, so a supplier's price for an item is the unit cost it was
    // last bought at (a shipment recorded as Received) or, when that's newer, the estimated unit cost on a
    // purchase order sent to that supplier.
    public class SupplierPriceReportDto
    {
        // Only suppliers that have a price for at least one item in the report, by name.
        public List<SupplierPriceColumnDto> Suppliers { get; set; } = new();
        public List<SupplierPriceRowDto> Rows { get; set; } = new();
        // Start of the window prices were taken from (null = all history).
        public DateTime? SinceUtc { get; set; }
    }

    public class SupplierPriceColumnDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsActive { get; set; }
    }

    public class SupplierPriceRowDto
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public int? CategoryId { get; set; }
        public string CategoryName { get; set; } = string.Empty;
        public decimal CurrentStock { get; set; }
        public decimal LowStockCount { get; set; }
        public decimal? CurrentCostPrice { get; set; }
        public decimal? CurrentSalePrice { get; set; }
        public List<SupplierPriceCellDto> Prices { get; set; } = new();
    }

    public static class SupplierPriceSources
    {
        public const string Received = "Received";
        public const string Ordered = "Ordered";
    }

    public class SupplierPriceCellDto
    {
        public int SupplierId { get; set; }
        // The supplier's latest price for the item and where it came from (SupplierPriceSources).
        public decimal UnitCost { get; set; }
        public DateTime Date { get; set; }
        public string Source { get; set; } = SupplierPriceSources.Received;
        public string Reference { get; set; } = string.Empty;
        // Lowest and highest unit cost this supplier received the item at in the window, and how much came in.
        public decimal? MinReceivedCost { get; set; }
        public decimal? MaxReceivedCost { get; set; }
        public decimal UnitsReceived { get; set; }
        public int TimesReceived { get; set; }
        public DateTime? LastReceivedDate { get; set; }
    }
}
