namespace Mercurius.Client
{
    // The quick date ranges the reports and the item History tab offer. Days are the device's local
    // calendar days (Manila for the store), both ends inclusive.
    public static class DateRangePresets
    {
        public const string Today = "today";
        public const string Yesterday = "yesterday";
        public const string Last7 = "7d";
        public const string Last30 = "30d";
        public const string ThisMonth = "month";
        public const string LastMonth = "lastmonth";
        public const string Last90 = "90d";
        public const string ThisYear = "year";
        public const string AllTime = "all";
        public const string Custom = "custom";

        public static readonly (string Key, string Label)[] Reports =
        {
            (Today, "Today"), (Yesterday, "Yesterday"), (Last7, "Last 7 days"), (Last30, "Last 30 days"),
            (ThisMonth, "This month"), (LastMonth, "Last month"), (Last90, "Last 90 days"), (ThisYear, "This year"), (Custom, "Custom dates")
        };

        // (null, null) = all time.
        public static (DateTime? From, DateTime? To) Resolve(string key, DateTime? customFrom = null, DateTime? customTo = null)
        {
            var today = DateTime.Today;
            var firstOfMonth = new DateTime(today.Year, today.Month, 1);
            return key switch
            {
                Today => (today, today),
                Yesterday => (today.AddDays(-1), today.AddDays(-1)),
                Last7 => (today.AddDays(-6), today),
                Last30 => (today.AddDays(-29), today),
                ThisMonth => (firstOfMonth, today),
                LastMonth => (firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1)),
                Last90 => (today.AddDays(-89), today),
                ThisYear => (new DateTime(today.Year, 1, 1), today),
                Custom => (customFrom?.Date ?? today, customTo?.Date ?? today),
                _ => (null, null)
            };
        }

        public static string Describe(DateTime? from, DateTime? to) =>
            from == null && to == null ? "All time"
            : from == to ? $"{from:ddd d MMM yyyy}"
            : $"{from:d MMM yyyy} – {to:d MMM yyyy}";
    }
}
