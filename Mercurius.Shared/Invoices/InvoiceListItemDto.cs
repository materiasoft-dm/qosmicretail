namespace Mercurius.Shared.Invoices
{
    public class InvoiceListItemDto
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; } = string.Empty;
        public DateTime InvoiceDate { get; set; }
        public DateTime? InvoiceDueDate { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public int StatusId { get; set; }
        public string StatusName { get; set; } = string.Empty;
        // What the customer handed over (cash can be more than the sale).
        public decimal? PaidAmount { get; set; }
        // What the sale came to after discounts. Null in rows a device saved before this existed.
        public decimal? TotalAmount { get; set; }
        public bool HasRefund { get; set; }
        // What was sold, one entry per line in the order rung up, so the list can show it without opening the invoice.
        public List<InvoiceListLineDto> Lines { get; set; } = new();
    }

    public class InvoiceListLineDto
    {
        public string ProductName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
    }

    public class InvoiceListResultDto
    {
        public List<InvoiceListItemDto> Items { get; set; } = new();
        public int Total { get; set; }
    }

    public class InvoiceItemRowDto
    {
        public int InvoiceItemId { get; set; }
        // GCashItems: a cash-in or cash-out line is money passed on, not a sale.
        public int? GCashKind { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal QuantitySold { get; set; }
        public decimal QuantityRefunded { get; set; }
        public decimal SalePrice { get; set; }
        // What one unit actually sold for (a custom line total wins over the list price) and the
        // line's total at that price. Equal to SalePrice / SalePrice × qty when nothing was discounted.
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        // The discount given at the till, e.g. "Senior Citizen (20%)"; null when none or not recorded.
        public string? DiscountName { get; set; }
        public decimal QuantityRemaining => QuantitySold - QuantityRefunded;
    }

    // One refund (an InvoiceRefund and its lines) on the Refunds page.
    public class RefundListItemDto
    {
        public int Id { get; set; }
        public string RefundNumber { get; set; } = string.Empty;
        public DateTime DateRefunded { get; set; }
        public int InvoiceId { get; set; }
        public string InvoiceNumber { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        // e.g. "Paracetamol 500mg" or "Paracetamol 500mg +2 more".
        public string Products { get; set; } = string.Empty;
        public int LineCount { get; set; }
        public decimal Quantity { get; set; }
        // What the refunded quantity was sold for (custom line totals respected).
        public decimal Amount { get; set; }
        public string Reasons { get; set; } = string.Empty;
        public int RestockedLines { get; set; }
        public string RefundedBy { get; set; } = string.Empty;
        public string? Notes { get; set; }
    }

    public class RefundListResultDto
    {
        public List<RefundListItemDto> Items { get; set; } = new();
        public int Total { get; set; }
    }

    public class RefundHistoryRowDto
    {
        public string RefundNumber { get; set; } = string.Empty;
        public DateTime DateRefunded { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public string ReasonName { get; set; } = string.Empty;
        public string? Remarks { get; set; }
        public bool WasRestocked { get; set; }
        public decimal Amount { get; set; }
        public string RefundedBy { get; set; } = string.Empty;
    }

    public class RefundReasonOptionDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class InvoiceDetailDto
    {
        public int Id { get; set; }
        public string InvoiceNumber { get; set; } = string.Empty;
        public DateTime InvoiceDate { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string StatusName { get; set; } = string.Empty;
        public decimal? PaidAmount { get; set; }
        // Cash | Card, plus where the sale came from (Web | MobileApp | Wholesale | Loyverse).
        public string? PaymentMethod { get; set; }
        public string? SourceChannel { get; set; }
        public string? SourceDeviceName { get; set; }
        public string? LocationName { get; set; }
        public string? LocationAddress { get; set; }
        public string? LocationPhone { get; set; }
        public string? CashierName { get; set; }
        public string? Notes { get; set; }
        // List price × qty, what was actually charged, and what has been refunded so far.
        public decimal Subtotal { get; set; }
        public decimal Total { get; set; }
        public decimal RefundedAmount { get; set; }
        public List<InvoiceItemRowDto> Items { get; set; } = new();
        public List<RefundHistoryRowDto> RefundHistory { get; set; } = new();
        public List<RefundReasonOptionDto> ActiveRefundReasons { get; set; } = new();
    }

    public class CreateRefundRequest
    {
        public int InvoiceItemId { get; set; }
        public decimal Quantity { get; set; }
        public int RefundReasonId { get; set; }
        public string? Notes { get; set; }
        public bool Restock { get; set; }
    }

    // Refund everything still unrefunded on an invoice. Lines are the quantities the person confirmed;
    // the server refuses (409) if they no longer match what is left, so a resend can't refund more.
    public class RefundWholeInvoiceRequest
    {
        public int RefundReasonId { get; set; }
        public string? Notes { get; set; }
        public bool Restock { get; set; }
        public List<RefundLineRequest> Lines { get; set; } = new();
    }

    public class RefundLineRequest
    {
        public int InvoiceItemId { get; set; }
        public decimal Quantity { get; set; }
    }
}
