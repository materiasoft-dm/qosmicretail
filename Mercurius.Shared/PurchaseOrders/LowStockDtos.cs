namespace Mercurius.Shared.PurchaseOrders
{
    /// <summary>An item that sells and is running out.</summary>
    public class LowStockItemDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public decimal Stock { get; set; }
        /// <summary>The item's own low stock warning (0: none).</summary>
        public decimal Warning { get; set; }
        /// <summary>Units sold in the last <see cref="LowStock.SalesDays"/> days.</summary>
        public decimal Sold { get; set; }
        /// <summary>Units on their way: on recent orders and drafts, not received yet.</summary>
        public decimal OnOrder { get; set; }
        /// <summary>Null for someone who may not see costs.</summary>
        public decimal? UnitCost { get; set; }
    }

    /// <summary>Which items are running low, and how many to order.</summary>
    public static class LowStock
    {
        public const int SalesDays = 30;
        /// <summary>Lasting less than this at the pace it sells is low, whatever the item's own warning says (most items have none).</summary>
        public const int LowDays = 7;
        /// <summary>An order is on its way for this long. With Loyverse the delivery is entered there, so the order here is never marked received.</summary>
        public const int OrderDays = 14;

        public static readonly int[] EnoughForDays = { 7, 14, 30 };
        public const int DefaultEnoughForDays = 14;

        public static bool IsLow(LowStockItemDto item) =>
            item.Sold > 0 && (Coming(item) <= item.Warning || DaysLeft(item) < LowDays);

        /// <summary>How long what is here and on its way lasts at the pace it sells.</summary>
        public static decimal DaysLeft(LowStockItemDto item) => Coming(item) / (item.Sold / SalesDays);

        /// <summary>Enough for that many days without going below the item's own warning.</summary>
        public static int ToOrder(LowStockItemDto item, int days) =>
            Math.Max(1, (int)Math.Ceiling(item.Sold / SalesDays * days + item.Warning - Coming(item)));

        // Below zero means that more was sold than was counted in: the shelf is empty, not less than empty.
        private static decimal Coming(LowStockItemDto item) => Math.Max(0, item.Stock) + item.OnOrder;
    }
}
