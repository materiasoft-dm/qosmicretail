using Mercurius.Shared.GCash;

namespace Mercurius.Client
{
    // Wording shared by the Cash & GCash page, its dialogs and the dashboard widget.
    public static class GCashText
    {
        public static string When(DateTime utc)
        {
            var local = LocalTime.FromUtc(utc);
            return local.Date == DateTime.Today ? local.ToString("h:mm tt") : local.ToString("ddd MMM d, h:mm tt");
        }

        public static string CancelledText(GCashMovementDto m) =>
            "Cancelled" + (string.IsNullOrEmpty(m.CancelledBy) ? "" : $" by {m.CancelledBy}") + (m.CancelledUtc is DateTime at ? $", {When(at)}" : "");

        public static string Signed(decimal value) =>
            value > 0 ? "+" + Money.Format(value) : value < 0 ? "−" + Money.Format(-value) : Money.Format(0m);

        public static string Difference(decimal value) =>
            value == 0 ? "Matches" : value < 0 ? $"{Money.Format(-value)} short" : $"{Money.Format(value)} over";
    }
}
