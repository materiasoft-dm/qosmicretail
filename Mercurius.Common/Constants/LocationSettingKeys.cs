namespace Mercurius.Common.Constants
{
    public static class LocationSettingKeys
    {
        // Dashboard targets in pesos of sales (invariant decimal). No row = no target.
        public const string DailySalesTargetAmount = "Daily Sales Target (PHP)";
        public const string MonthlySalesTargetAmount = "Monthly Sales Target (PHP)";

        // Old targets counted sales (number of receipts, default 10) and are no longer read.
        // Location.MetaMonthlyTargetSalesCount is the old monthly one.
        public const string DailySalesTarget = "Daily Sales Target";
        public const string MonthlySalesTarget = "Monthly Sales Target";
    }

    // Reads/writes the peso targets stored as LocationSetting values.
    public static class LocationTargets
    {
        public static decimal? Parse(string? value) =>
            decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

        public static string Format(decimal value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
