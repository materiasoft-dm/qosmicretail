using Mercurius.Services;
using Mercurius.Shared.Configuration;
using Xunit;

namespace Mercurius.Tests.Receipts
{
    // What the AI receipt reader is told follows the business type and its expiry switch.
    public class ReceiptPromptTests
    {
        [Theory]
        [InlineData(BusinessTypes.Retail, "for a retail store in the Philippines")]
        [InlineData(BusinessTypes.Food, "for a restaurant in the Philippines")]
        public void OtherShops_ArentReadAsAPharmacy(string type, string expected)
        {
            var business = new TenantBusiness(BusinessTypes.Of(type), TracksExpiry: false);
            var text = ReceiptPrompt.Instructions(business) + ReceiptPrompt.CatalogText(new(), business);
            Assert.Contains(expected, text);
            Assert.Contains("null for the batch number and expiry date", text);
            Assert.DoesNotContain("pharmacy", text);
            Assert.DoesNotContain("tablet", text);
        }

        [Fact]
        public void Pharmacy_KeepsItsStrengthsAndExpiry()
        {
            var text = ReceiptPrompt.Instructions(new TenantBusiness(BusinessTypes.Of(BusinessTypes.Pharmacy), TracksExpiry: true));
            Assert.Contains("for a pharmacy in the Philippines", text);
            Assert.Contains("HCl = hydrochloride", text);
            Assert.Contains("expiry as YYYY-MM-DD", text);
        }

        [Fact]
        public void UnknownOrMissingType_IsAPharmacy()
        {
            Assert.Equal(BusinessTypes.Pharmacy, BusinessTypes.Of(null).Key);
            Assert.Equal(BusinessTypes.Pharmacy, BusinessTypes.Of("bank").Key);
        }
    }
}
