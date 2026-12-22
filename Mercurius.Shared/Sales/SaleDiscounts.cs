using System;
using System.Collections.Generic;
using System.Linq;

namespace Mercurius.Shared.Sales
{
    // An active discount the till can apply (set up in Settings → Discounts).
    public class DiscountOptionDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsPercentage { get; set; }
        public decimal Value { get; set; }
        public string Label => SaleDiscounts.Label(Name, IsPercentage, Value);
    }

    // One discount on a ticket and the products it comes off. The name and rate are what the ticket
    // showed: checkout refuses the sale if the discount has changed since, while a sale made offline
    // keeps them, since the customer already paid.
    public class SaleDiscountRequest
    {
        public int DiscountId { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsPercentage { get; set; }
        public decimal Value { get; set; }
        public List<int> ProductIds { get; set; } = new();
    }

    // The arithmetic both the ticket and the server use, so the total the customer is shown is the one recorded.
    public static class SaleDiscounts
    {
        // "Senior Citizen (20%)", "Promo (₱50.00)": kept on the sale, so it still says the rate that
        // was given after the discount is edited.
        public static string Label(string name, bool isPercentage, decimal value) =>
            isPercentage ? $"{name} ({value:0.##}%)" : $"{name} (₱{value:N2})";

        // What comes off each line, in order. A percentage is taken from every line; a fixed amount is
        // taken once (never more than the lines add up to) and shared between them by their size.
        public static decimal[] Split(bool isPercentage, decimal value, IReadOnlyList<decimal> lineTotals)
        {
            if (isPercentage) return lineTotals.Select(t => Math.Min(t, Round(t * value / 100m))).ToArray();

            var result = new decimal[lineTotals.Count];
            var sum = lineTotals.Sum();
            if (sum <= 0) return result;
            var amount = Math.Min(value, sum);
            // Rounding the running total rather than each share makes the shares add up to the amount.
            decimal running = 0, given = 0;
            for (var i = 0; i < result.Length; i++)
            {
                running += lineTotals[i];
                var upTo = i == result.Length - 1 ? amount : Round(amount * running / sum);
                result[i] = Math.Min(lineTotals[i], upTo - given);
                given = upTo;
            }
            return result;
        }

        private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    }
}
