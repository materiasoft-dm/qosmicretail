using Mercurius.Shared.Products;
using Xunit;

namespace Mercurius.Tests.Products
{
    /// <summary>Which item a scanned code means.</summary>
    public class ScannedCodeTests
    {
        [Theory]
        [InlineData("4800361410816", " 4800361410816 ", true)]
        [InlineData("036000291452", "0036000291452", true)]     // American products: 12 digits, sent as 13 by some scanners
        [InlineData("0036000291452", "036000291452", true)]
        [InlineData("00036000291452", "036000291452", true)]
        [InlineData("BIO-500", "bio-500", true)]
        [InlineData("4800361410816", "800361410816", false)]    // the first digit wasn't a 0
        [InlineData("4800361410816", "48003614108", false)]
        [InlineData("4800361410816", "14800361410816", false)]
        [InlineData("01234567", "1234567", false)]              // zeros only don't count in the long ones
        [InlineData(null, "4800361410816", false)]
        [InlineData(" ", " ", false)]
        public void SameBarcode_IsTheWholeCode_HoweverItIsWritten(string? saved, string scanned, bool same) =>
            Assert.Equal(same, ScannedCode.SameBarcode(saved, scanned));

        [Fact]
        public void Find_GoesByBarcode_AndByTheSkuOnlyWhenNoneHasIt()
        {
            var items = new (string Name, string? Barcode, string? Sku)[]
            {
                ("Biogesic", "4800153130012", "10001"), ("Neozep", null, "10002"), ("Tape", "10002", "10003"), ("Soap Pink", "480111", "S1"), ("Soap White", "480111", "S2")
            };
            string Found(string code) => string.Join(",", ScannedCode.Find(items, code, i => i.Barcode, i => i.Sku).Select(i => i.Name));

            Assert.Equal("Biogesic", Found("4800153130012"));
            Assert.Equal("Biogesic", Found("10001"));
            Assert.Equal("Tape", Found("10002"));
            Assert.Equal("Soap Pink,Soap White", Found("480111"));
            Assert.Equal("Soap Pink", Found("s1"));
            Assert.Equal("", Found("48001531300"));
            Assert.Equal("", Found("Bio"));
        }

        [Theory]
        [InlineData("48001234", true)]
        [InlineData("4800361410816", true)]
        [InlineData("1000000", false)]
        [InlineData("12345678.5", false)]
        [InlineData(null, false)]
        public void LooksLikeBarcode_IsWhatNobodyTypesAsAQuantity(string? text, bool expected) => Assert.Equal(expected, ScannedCode.LooksLikeBarcode(text));
    }
}
