using Mercurius.Shared.Account;
using Xunit;

namespace Mercurius.Tests.Identity
{
    public class SignInNamesTests
    {
        [Theory]
        [InlineData(@" pnbmexico\ghen ", @"pnbmexico\ghen")]
        [InlineData("pnbmexico/ghen", @"pnbmexico\ghen")]
        [InlineData(" a/b@example.com ", "a/b@example.com")]
        [InlineData(null, "")]
        public void Normalize_AcceptsEitherSlash_ButLeavesEmailsAlone(string? typed, string expected) =>
            Assert.Equal(expected, SignInNames.Normalize(typed));

        [Theory]
        [InlineData("PNB Mexico", "pnbmexico")]
        [InlineData("Botika ñ & Co.", "botikaco")]
        [InlineData("A1", null)]
        public void Suggest_KeepsLettersAndDigits(string name, string? expected) =>
            Assert.Equal(expected, SignInNames.Suggest(name));

        [Theory]
        [InlineData("ghen", true)]
        [InlineData("ghen.d-1", true)]
        [InlineData("g", false)]
        [InlineData("ghen d", false)]
        [InlineData("-ghen", false)]
        [InlineData(@"pnb\ghen", false)]
        [InlineData("ghen@x", false)]
        [InlineData("ghen\n", false)]
        public void Usernames_AreCheckedStrictly(string name, bool valid) =>
            Assert.Equal(valid, SignInNames.IsValidUsername(name));
    }
}
