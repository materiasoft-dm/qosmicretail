namespace Mercurius.Shared.Loyverse
{
    public class LoyverseSettingsDto
    {
        /// <summary>A token is saved. The token itself is never sent back.</summary>
        public bool HasToken { get; set; }
        public DateTime? LastSyncUtc { get; set; }
        public string? LastSyncSummary { get; set; }
    }

    public class SaveLoyverseTokenRequest
    {
        public string Token { get; set; } = string.Empty;
    }

    public class LoyverseConnectionDto
    {
        public bool Ok { get; set; }
        public string? BusinessName { get; set; }
        public string? Error { get; set; }
    }

    public class StartLoyverseSyncRequest
    {
        /// <summary>Match each product's stock to Loyverse's count; what new sales don't explain is recorded as an adjustment.</summary>
        public bool UpdateStock { get; set; } = true;
        public bool ImportSales { get; set; } = true;
    }

    public class LoyverseSyncStatusDto
    {
        /// <summary>Idle, Running, Completed or Failed.</summary>
        public string Status { get; set; } = "Idle";
        public string Stage { get; set; } = string.Empty;
        public int ProductsCreated { get; set; }
        public int ProductsUpdated { get; set; }
        public int CategoriesCreated { get; set; }
        public int StockAdjusted { get; set; }
        public int SalesImported { get; set; }
        public int SalesAlreadyThere { get; set; }
        public int SalesSkipped { get; set; }
        /// <summary>New sales (made after the last stock sync) that took their quantity out of stock, and how many units.</summary>
        public int SalesDeductedStock { get; set; }
        public decimal UnitsSold { get; set; }
        public int Total { get; set; }
        public int Processed { get; set; }
        public string? Error { get; set; }
        public List<string> Log { get; set; } = new();
        public DateTime? StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
    }
}
