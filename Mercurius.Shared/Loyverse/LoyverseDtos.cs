namespace Mercurius.Shared.Loyverse
{
    public class LoyverseSettingsDto
    {
        /// <summary>A token is saved. The token itself is never sent back.</summary>
        public bool HasToken { get; set; }
        public DateTime? LastSyncUtc { get; set; }
        public string? LastSyncSummary { get; set; }
        /// <summary>Why the last sync stopped. Null when it worked.</summary>
        public string? LastError { get; set; }
        /// <summary>When a sync last started, whether or not it worked.</summary>
        public DateTime? LastAttemptUtc { get; set; }
        /// <summary>How often it runs by itself (<see cref="LoyverseAutoSyncTimes.Choices"/>). Null: only when someone starts it.</summary>
        public int? AutoSyncMinutes { get; set; }
    }

    public class SaveLoyverseAutoSyncRequest
    {
        public int? Minutes { get; set; }
    }

    public static class LoyverseAutoSyncTimes
    {
        public const int Default = 15;
        public static readonly int[] Choices = { 5, 15, 30, 60 };
        public static string Every(int minutes) => minutes == 60 ? "Every hour" : $"Every {minutes} minutes";

        /// <summary>When the next sync is due. Null when it doesn't run by itself.</summary>
        public static DateTime? Next(int? minutes, DateTime? lastAttemptUtc) =>
            minutes is int every ? lastAttemptUtc?.AddMinutes(every) ?? DateTime.MinValue : null;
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
        /// <summary>The browser's UTC offset, so times written into adjustment notes read in the shop's time.</summary>
        public int? UtcOffsetMinutes { get; set; }
    }

    public class LoyverseSyncStatusDto
    {
        /// <summary>Idle, Running, Completed or Failed.</summary>
        public string Status { get; set; } = "Idle";
        /// <summary>The current step, e.g. "Reading sales from Loyverse".</summary>
        public string Stage { get; set; } = string.Empty;
        /// <summary>What exactly is happening within the step right now, e.g. "Page 3 · 750 receipts so far".</summary>
        public string? Detail { get; set; }
        public DateTime? StageStartedAt { get; set; }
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
        /// <summary>Refund receipts recorded as refunds against their imported sale, ones already here, and ones whose sale isn't here.</summary>
        public int RefundsImported { get; set; }
        public int RefundsAlreadyThere { get; set; }
        public int RefundsSkipped { get; set; }
        /// <summary>Units new refunds (made after the last stock sync) put back into stock.</summary>
        public decimal UnitsRefunded { get; set; }
        /// <summary>Imported sales cancelled in Loyverse since, now reversed here (no longer counted as sales).</summary>
        public int SalesCancelled { get; set; }
        /// <summary>Imported refunds cancelled in Loyverse since, now reversed here.</summary>
        public int RefundsCancelled { get; set; }
        /// <summary>Cancelled receipts that were never imported (nothing to undo) or were already reversed.</summary>
        public int CancelledIgnored { get; set; }
        /// <summary>Net units cancellations made after the last stock sync moved (sales back in, refunds back out).</summary>
        public decimal UnitsFromCancellations { get; set; }
        public int Total { get; set; }
        public int Processed { get; set; }
        public string? Error { get; set; }
        /// <summary>The activity feed, oldest first (the last 300 entries).</summary>
        public List<LoyverseLogEntryDto> Entries { get; set; } = new();
        public DateTime? StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
    }

    public class LoyverseLogEntryDto
    {
        public DateTime AtUtc { get; set; }
        public string Message { get; set; } = string.Empty;
        /// <summary>step (a new stage began), info, wait (throttled/retrying), warn, error, done.</summary>
        public string Kind { get; set; } = "info";
    }
}
