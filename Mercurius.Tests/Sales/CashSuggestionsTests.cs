using System.Linq;
using Mercurius.Shared.Sales;
using Xunit;

namespace Mercurius.Tests
{
    /// <summary>The cash buttons on the payment window: the exact amount, then what people are likely to hand over.</summary>
    public class CashSuggestionsTests
    {
        [Theory]
        [InlineData(12.5, new[] { 12.5, 20, 50, 100 })]
        [InlineData(220, new double[] { 220, 300, 500, 1000 })]
        [InlineData(100, new double[] { 100, 500, 1000 })]
        [InlineData(1000, new[] { 1000.0 })]
        [InlineData(1230, new double[] { 1230, 1300, 1500, 2000 })]
        public void For_StartsExact_ThenLikelyNotes(double total, double[] expected) =>
            Assert.Equal(expected.Select(e => (decimal)e), CashSuggestions.For((decimal)total));

        [Fact]
        public void For_NeverSuggestsTooLittle_AndAtMostFour()
        {
            for (var total = 1m; total < 3000; total += 37.25m)
            {
                var amounts = CashSuggestions.For(total);
                Assert.InRange(amounts.Count, 1, 4);
                Assert.Equal(total, amounts[0]);
                Assert.Equal(amounts.Distinct().OrderBy(a => a), amounts);
            }
        }
    }
}
