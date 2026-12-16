namespace Mercurius.Shared.Dashboard
{
    // One calendar day of sales at the current branch (the viewer's own day), for the dashboard's
    // "Sales overview": the day picked with the back/forward arrows, compared with the day before.
    public class DaySalesSummaryDto
    {
        // The viewer's local calendar day.
        public DateTime Date { get; set; }
        public bool IsToday { get; set; }

        public DayFiguresDto Day { get; set; } = new();
        public DayFiguresDto PreviousDay { get; set; } = new();

        // Net sales by the hour the sale was rung up (24 entries, local hours 0-23).
        public List<decimal> Hourly { get; set; } = new();

        // What sold that day, biggest earner first. Empty (and ItemsIncluded false) unless the user
        // may see the "Items sold today" widget.
        public bool ItemsIncluded { get; set; }
        public List<DayItemDto> Items { get; set; } = new();
    }

    public class DayFiguresDto
    {
        // Sales rung up that day (cancelled sales left out).
        public int Receipts { get; set; }
        // What those sales charged, after discounts.
        public decimal GrossSales { get; set; }
        // Refunds made that day (whichever day the sale was), like Loyverse counts them.
        public decimal Refunds { get; set; }
        public decimal NetSales => GrossSales - Refunds;
        // Net sales minus their cost. Null unless the user may see cost prices.
        public decimal? Profit { get; set; }
    }

    public class DayItemDto
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal Amount { get; set; }
    }
}
