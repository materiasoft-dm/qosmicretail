using System;

namespace Mercurius.Shared.Reports
{
    // Prices already include VAT. The sales reports only show how much of what was charged is VAT; nothing
    // is ever added to a price. The rate, and whether to show VAT at all, are the business's own (Settings → Tax).
    public static class Vat
    {
        // The VAT inside a VAT-inclusive amount: 112 at 12% holds 12.
        public static decimal Included(decimal amount, decimal rate) =>
            rate <= 0 ? 0 : Math.Round(amount * rate / (100 + rate), 2, MidpointRounding.AwayFromZero);

        public static string Label(decimal rate) => $"VAT ({rate:0.##}%)";

        public static string? Problem(decimal? rate) =>
            rate is null ? "Enter the VAT percentage."
            : rate <= 0 || rate > 100 ? "The VAT percentage must be more than 0 and at most 100."
            : decimal.Round(rate.Value, 2) != rate ? "Use at most 2 decimal places."
            : null;
    }

    public class TaxSettingsDto
    {
        public decimal? VatRate { get; set; }
        public bool ShowVat { get; set; }
    }
}
