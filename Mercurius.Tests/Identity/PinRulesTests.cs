using Mercurius.Shared.Account;
using Xunit;

namespace Mercurius.Tests.Identity
{
    public class PinRulesTests
    {
        [Theory]
        [InlineData("2580")]
        [InlineData("90210")]
        [InlineData("112233")]
        public void Accepts(string pin) => Assert.Null(PinRules.Problem(pin));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("123")]
        [InlineData("2580963")]
        [InlineData("25a0")]
        [InlineData("٢٥٨٠")]   // digits, but not ones a till's keypad types
        [InlineData("0000")]
        [InlineData("1234")]
        [InlineData("987654")]
        public void Refuses(string? pin) => Assert.NotNull(PinRules.Problem(pin));

        [Theory]
        [InlineData("Ana Cruz", "AC")]
        [InlineData("Ghen", "G")]
        [InlineData(@"pnbmexico\ghen", "PG")]
        [InlineData("  ", "?")]
        [InlineData(null, "?")]
        public void Initials(string? name, string expected) => Assert.Equal(expected, PersonName.Initials(name));
    }
}
