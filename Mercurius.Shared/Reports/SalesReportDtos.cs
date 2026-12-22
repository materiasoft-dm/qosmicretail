using System;
using System.Collections.Generic;

namespace Mercurius.Shared.Reports
{
    // Reports → Item sales history: every sale line of one product in a date range.
    // Cancelled sales are left out (as on the dashboard). A line's refunded quantity/amount is whatever has
    // been refunded against it so far, whenever that happened, so "net" is what the sale finally earned.
    public class ItemSalesReportDto
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = "";
        public string ProductCode { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public decimal CurrentStock { get; set; }
        public decimal? CurrentSalePrice { get; set; }
        // False when the user may not see cost prices: CostTotal is then null on every line.
        public bool ShowsCost { get; set; }
        // VAT inside the amounts, in percent (Vat.Included). 0: VAT isn't shown.
        public decimal VatRate { get; set; }
        public List<ItemSaleLineDto> Lines { get; set; } = new();
    }

    public class ItemSaleLineDto
    {
        public int InvoiceId { get; set; }
        public string InvoiceNumber { get; set; } = "";
        public DateTime DateUtc { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        // What the customer was charged for the line (a discounted line keeps what was charged).
        public decimal Total { get; set; }
        // What was taken off the list price (already out of Total), and which discount, when the sale says.
        public decimal Discount { get; set; }
        public string? DiscountName { get; set; }
        public decimal RefundedQuantity { get; set; }
        public decimal RefundedAmount { get; set; }
        public decimal? CostTotal { get; set; }
        public string? Channel { get; set; }
        public string? Customer { get; set; }
        public string? Cashier { get; set; }
        public bool IsWholesale { get; set; }
    }

    // Reports → Top-selling items: one row per product sold in the date range.
    public class TopItemsReportDto
    {
        public bool ShowsCost { get; set; }
        // VAT inside the amounts, in percent (Vat.Included). 0: VAT isn't shown.
        public decimal VatRate { get; set; }
        public List<TopItemRowDto> Rows { get; set; } = new();
    }

    public class TopItemRowDto
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = "";
        public string ProductCode { get; set; } = "";
        public int? CategoryId { get; set; }
        public string CategoryName { get; set; } = "";
        public decimal CurrentStock { get; set; }
        // Number of sales (invoices) the item was on.
        public int SalesCount { get; set; }
        public decimal QuantitySold { get; set; }
        public decimal QuantityRefunded { get; set; }
        public decimal Sales { get; set; }
        public decimal Refunds { get; set; }
        public decimal NetQuantity => QuantitySold - QuantityRefunded;
        public decimal NetSales => Sales - Refunds;
        // Cost of the units kept (sold minus refunded). Null when the user may not see costs.
        public decimal? NetCost { get; set; }
        public decimal? Profit => NetCost.HasValue ? NetSales - NetCost.Value : null;
    }
}
