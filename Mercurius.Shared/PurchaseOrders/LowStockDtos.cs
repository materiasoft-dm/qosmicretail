namespace Mercurius.Shared.PurchaseOrders
{
    /// <summary>
    /// An item that sold out or is running out. The brands of one generic are one entry: the brand that sells best, with the stock, sales and
    /// orders of all of them.
    /// </summary>
    public class LowStockItemDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        /// <summary>"Losartan 50mg" when this is a generic, else null.</summary>
        public string? GenericName { get; set; }
        /// <summary>The brands of that generic that are counted in here, the one that sells best first. Empty when this isn't a generic.</summary>
        public List<LowStockBrandDto> Brands { get; set; } = new();
        public decimal Stock { get; set; }
        /// <summary>The item's own low stock warning (0: none).</summary>
        public decimal Warning { get; set; }
        /// <summary>Since when there is none left (the last sale, or later when Loyverse says so). Null when there is some.</summary>
        public DateTime? SoldOutUtc { get; set; }
        /// <summary>Units sold in the last <see cref="LowStock.SalesDays"/> days. For an item that sold out: in that many days up to its last sale.</summary>
        public decimal Sold { get; set; }
        /// <summary>Units on their way: on recent orders and drafts, not received yet.</summary>
        public decimal OnOrder { get; set; }
        /// <summary>What it cost last. Null for someone who may not see costs.</summary>
        public decimal? UnitCost { get; set; }
        /// <summary>Where it is usually bought (null: nobody has said).</summary>
        public int? SupplierId { get; set; }
        public string? SupplierName { get; set; }
    }

    public class LowStockBrandDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public string? BrandName { get; set; }
        /// <summary>What it cost last. Null for someone who may not see costs.</summary>
        public decimal? UnitCost { get; set; }
        public int? SupplierId { get; set; }
    }

    /// <summary>Which items are running low, and how many to order.</summary>
    public static class LowStock
    {
        public const int SalesDays = 30;
        /// <summary>Lasting less than this at the pace it sells is low, whatever the item's own warning says (most items have none).</summary>
        public const int LowDays = 7;
        /// <summary>An order is on its way for this long. With Loyverse the delivery is typed in there, so an order here can stay open after it arrived.</summary>
        public const int OrderDays = 14;

        /// <summary>Whether what was ordered then can be what was delivered on that day.</summary>
        public static bool CanArriveOn(DateTime day, DateTime ordered) => ordered.Date <= day.Date && ordered.Date >= day.Date.AddDays(-OrderDays);

        public static readonly int[] EnoughForDays = { 7, 14, 30 };
        public const int DefaultEnoughForDays = 14;

        /// <summary>How far back an item may have sold out to be listed: whoever orders chooses. An item that never had any stock never is.</summary>
        public static readonly int[] SoldOutMonths = { 1, 3, 6, 12 };
        public const int DefaultSoldOutMonths = 3;
        public const int MaxSoldOutMonths = 12;

        public static bool IsLow(LowStockItemDto item) => item.Sold > 0
            ? Coming(item) <= item.Warning || DaysLeft(item) < LowDays
            : item.SoldOutUtc != null && item.OnOrder <= 0; // sold out, by sales that aren't in Mercurius

        public static bool IsSoldOut(LowStockItemDto item) => item.Stock <= 0;

        public static bool SoldOutWithin(LowStockItemDto item, int months, DateTime nowUtc) => item.SoldOutUtc >= nowUtc.AddMonths(-months);

        /// <summary>For a short list: the first of what sold out, then the first of what is running low. Half each, as the one is often so long that
        /// the other would never be seen; more of one when there is less of the other.</summary>
        public static List<LowStockItemDto> MostUrgent(List<LowStockItemDto> listed, int count)
        {
            var soldOut = listed.Where(IsSoldOut).ToList();
            var runningLow = listed.Where(i => !IsSoldOut(i)).ToList();
            return soldOut.Take(Math.Max(count / 2, count - runningLow.Count)).Concat(runningLow.Take(Math.Max(count / 2, count - soldOut.Count))).ToList();
        }

        /// <summary>How long what is here and on its way lasts at the pace it sells.</summary>
        public static decimal DaysLeft(LowStockItemDto item) => Coming(item) == 0 ? 0 : Coming(item) / (item.Sold / SalesDays);

        /// <summary>Enough for that many days without going below the item's own warning.</summary>
        public static int ToOrder(LowStockItemDto item, int days) =>
            Math.Max(1, (int)Math.Ceiling(item.Sold / SalesDays * days + item.Warning - Coming(item)));

        // Below zero means that more was sold than was counted in: the shelf is empty, not less than empty.
        private static decimal Coming(LowStockItemDto item) => Math.Max(0, item.Stock) + item.OnOrder;
    }
}
