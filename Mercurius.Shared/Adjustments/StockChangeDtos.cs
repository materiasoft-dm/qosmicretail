namespace Mercurius.Shared.Adjustments
{
    // "Adjust stock" on a product's page and Inventory → Stock Approvals (StockChangesApiController).

    public static class StockChangeStatus
    {
        public const string Waiting = "Waiting";
        public const string Approved = "Approved";
        public const string Declined = "Declined";
        public const string Withdrawn = "Withdrawn";
    }

    public static class StockChangeRules
    {
        public const int MaxNoteLength = 500;
    }

    /// <summary>What "Adjust stock" on a product's page needs.</summary>
    public class ProductStockDto
    {
        public decimal CurrentStock { get; set; }
        /// <summary>False: what this person changes waits for approval.</summary>
        public bool ChangesAtOnce { get; set; }
        public bool CanApprove { get; set; }
        public List<AdjustmentReasonOptionDto> Reasons { get; set; } = new();
        public List<StockChangeDto> Waiting { get; set; } = new();
    }

    public class StockChangeDto
    {
        public int Id { get; set; }
        // StockChangeStatus.
        public string Status { get; set; } = string.Empty;
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        /// <summary>Above zero adds stock, below takes it off.</summary>
        public decimal Difference { get; set; }
        /// <summary>The stock when it was asked for.</summary>
        public decimal StockSeen { get; set; }
        /// <summary>The stock now.</summary>
        public decimal CurrentStock { get; set; }
        public string ReasonName { get; set; } = string.Empty;
        public string? Note { get; set; }
        public string? BranchName { get; set; }
        public DateTime RequestedAt { get; set; }
        public string? RequestedBy { get; set; }
        /// <summary>The person looking asked for it, so they can take it back while it waits.</summary>
        public bool IsMine { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? DecidedBy { get; set; }
        public string? DecisionNote { get; set; }
    }

    public class CreateStockChangeRequest
    {
        public int ProductId { get; set; }
        // Named in the Outbox when it's saved without a connection.
        public string? ProductName { get; set; }
        public decimal StockSeen { get; set; }
        // Above zero adds stock, below takes it off.
        public decimal Difference { get; set; }
        // From ProductStockDto.Reasons; 0 is the built-in "Stock correction" before its first use.
        public int ReasonId { get; set; }
        public string? Note { get; set; }
        // When it was entered (UTC); null = now.
        public DateTime? RequestedAt { get; set; }
    }

    public class DeclineStockChangeRequest
    {
        public string? Note { get; set; }
    }
}
