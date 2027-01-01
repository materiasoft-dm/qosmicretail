namespace Mercurius.Shared.Dashboard
{
    // Dashboard widget ids — also the WidgetId stored in a user's saved layout.
    public static class DashboardWidgets
    {
        public const string MonthlyTarget = "MonthlyTargetWidget";
        public const string DailySales = "DailySalesWidget";
        public const string DailySalesTrend = "DailySalesTrendWidget";
        public const string PreviousMonthSales = "PreviousMonthSalesWidget";
        public const string MonthlyNewCustomers = "MonthlyNewCustomers";
        public const string ItemsSoldToday = "ItemsSoldTodayWidget";
        public const string StockWarning = "StockWarningWidget";
        public const string ExpiryAlerts = "ExpiryAlertsWidget";
        public const string Shortcuts = "ShortcutWidget";
        // Shortcut to Settings → Loyverse Sync with the last sync's time; for whoever may run the sync.
        public const string LoyverseSync = "LoyverseSyncWidget";
        // Adds an item to a draft purchase order from a dialog.
        public const string QuickOrder = "QuickOrderWidget";
        // What the cash drawer and the GCash wallet should hold now.
        public const string Cash = "CashWidget";
    }

    // Only the widgets the user may see are filled in (and listed in VisibleWidgets) — each is
    // gated by its own "Dashboard Widget - …" permission, so e.g. revenue never reaches a role
    // that isn't allowed to see it.
    public class DashboardDto
    {
        public List<string> VisibleWidgets { get; set; } = new();

        public decimal TodaySales { get; set; }
        // Null unless the user may see cost prices (profit is sales minus cost), so it can't be
        // worked out from a role that isn't allowed to see cost.
        public decimal? TodayProfit { get; set; }
        public decimal ThisMonthSales { get; set; }
        public decimal PreviousMonthSales { get; set; }

        // Peso targets for the branch (null = none set), measured against TodaySales and
        // PreviousMonthSales. The int count fields are kept (always 0) for app builds from before
        // the targets were in pesos, which still read them.
        public decimal? DailySalesTargetAmount { get; set; }
        public decimal? MonthlySalesTargetAmount { get; set; }

        public int DailySalesCount { get; set; }
        public int DailySalesTarget { get; set; }

        public int PreviousMonthSalesCount { get; set; }
        public int PreviousMonthSalesTarget { get; set; }

        // Sales per day for the last 30 days (the viewer's calendar days, oldest first, today last).
        public List<DailySalesPointDto> DailySalesTrend { get; set; } = new();

        public int NewCustomersThisMonth { get; set; }

        public int ItemsSoldTodayTotal { get; set; }
        public List<SoldItemDto> ItemsSoldToday { get; set; } = new();

        // Stock watch: how many items sold out and how many are running low (LowStock, as in "Add low stock items"), and the most urgent of them.
        public int SoldOutItems { get; set; }
        public int RunningLowItems { get; set; }
        public List<StockItemDto> LowestStockItems { get; set; } = new();
        // All active items. Only for app builds from before the two counts above, which still show it.
        public int TotalStockItems { get; set; }

        public int ExpiredCount { get; set; }
        public int ExpiringWithin30Days { get; set; }
        public int ExpiringWithin90Days { get; set; }
        public List<ExpiryItemDto> ExpiringItems { get; set; } = new();
    }

    public class DailySalesPointDto
    {
        // The viewer's local calendar day.
        public DateTime Date { get; set; }
        public decimal Amount { get; set; }
    }

    public class SoldItemDto
    {
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
    }

    // An item, or a generic with the stock and sales of all its brands.
    public class StockItemDto
    {
        // For a generic, of the brand that sells best.
        public string ProductCode { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public List<string> Brands { get; set; } = new();
        public decimal CurrentStock { get; set; }
        public decimal LowStockCount { get; set; }
        // Units sold in the last 30 days (sold out: in the 30 days up to its last sale).
        public decimal Sold { get; set; }
        // Null when there is some left.
        public DateTime? SoldOutUtc { get; set; }
    }

    public class ExpiryItemDto
    {
        public string ProductName { get; set; } = string.Empty;
        public string BatchNumber { get; set; } = string.Empty;
        public DateTime ExpiryDate { get; set; }
        public decimal RemainingQuantity { get; set; }
    }

    // One widget's place in a user's dashboard: its order, whether it spans the full width, and
    // whether they've hidden it.
    public class DashboardWidgetLayoutDto
    {
        public string WidgetId { get; set; } = string.Empty;
        public int Order { get; set; }
        public bool FullWidth { get; set; }
        public bool Hidden { get; set; }
    }
}
