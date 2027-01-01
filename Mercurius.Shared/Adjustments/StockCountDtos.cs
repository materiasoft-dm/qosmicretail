namespace Mercurius.Shared.Adjustments
{
    // Monthly stock count (Inventory → Monthly Stock Count, StockCountApiController).
    // Draft (staff count, save, come back) → Submitted → Approved (differences applied to stock),
    // or sent back to Draft with a note.

    public static class StockCountStatus
    {
        public const string NotStarted = "NotStarted";
        public const string Draft = "Draft";
        public const string Submitted = "Submitted";
        public const string Approved = "Approved";
    }

    /// <summary>One product on the count sheet, with its count (if counted).</summary>
    public class StockCountItemDto : Mercurius.Shared.Products.IProductChoice
    {
        int Mercurius.Shared.Products.IProductChoice.Id => ProductId;
        public int ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public string? GenericNotInName { get; set; }
        public string? Barcode { get; set; }
        public string? Category { get; set; }
        public StockCountLineDto? Count { get; set; }
    }

    public class StockCountLineDto
    {
        public int ProductId { get; set; }
        public decimal CountedQuantity { get; set; }
        // The system's stock and the difference are only sent to approvers, or once approved: staff
        // count blind, so they enter what they see rather than what they expect.
        public decimal? SystemQuantity { get; set; }
        public decimal? Difference { get; set; }
        public DateTime CountedAt { get; set; }
        public string? CountedBy { get; set; }
        public string? Note { get; set; }
    }

    public class StockCountPageDto
    {
        public string Period { get; set; } = string.Empty;
        // StockCountStatus.
        public string Status { get; set; } = StockCountStatus.NotStarted;
        public string? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public string? ReviewedBy { get; set; }
        public DateTime? ReviewedAt { get; set; }
        // The approver's note when the count was sent back (or approved).
        public string? ReviewNote { get; set; }
        // True when the signed-in user can see system stock and differences (approvers).
        public bool ShowsDifferences { get; set; }

        public List<StockCountItemDto> Items { get; set; } = new();
        // Items matching the search and filter.
        public int Total { get; set; }
        // The month's progress, over all active products (ignores search and filter).
        public int ActiveProducts { get; set; }
        public int Counted { get; set; }
        // Only with ShowsDifferences.
        public int? Mismatched { get; set; }
        public decimal? UnitsOver { get; set; }
        public decimal? UnitsShort { get; set; }
    }

    public class StockCountMonthDto
    {
        public string Period { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public int Counted { get; set; }
    }

    public class SaveStockCountRequest
    {
        public int ProductId { get; set; }
        // "yyyy-MM": the month being counted.
        public string Period { get; set; } = string.Empty;
        public decimal CountedQuantity { get; set; }
        // When it was counted (UTC); null = now.
        public DateTime? CountedAt { get; set; }
        public string? Note { get; set; }
    }

    public class StockCountReviewRequest
    {
        public string? Note { get; set; }
    }
}
