using System;
using System.Collections.Generic;
using System.Linq;

namespace Mercurius.Shared.Sales
{
    /// <summary>The amounts a customer is likely to hand over for a total: the exact amount, then what the peso notes come to.</summary>
    public static class CashSuggestions
    {
        private static readonly decimal[] Notes = { 20, 50, 100, 500, 1000 };

        public static List<decimal> For(decimal total)
        {
            // One note that covers it, or the total rounded up to whole 100s, 500s or 1,000s (₱1,208 → 1,300, 1,500, 2,000).
            var amounts = Notes.Where(n => n >= total)
                .Concat(Notes.Where(n => n >= 100).Select(n => Math.Ceiling(total / n) * n));
            return new[] { total }.Concat(amounts).Where(a => a >= total).Distinct().OrderBy(a => a).Take(4).ToList();
        }
    }
}
