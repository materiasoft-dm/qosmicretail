using Mercurius.Client.Services;
using Mercurius.Shared.Products;
using Xunit;

namespace Mercurius.Tests.Products
{
    /// <summary>What the product page sends when it is saved, from what was typed on it (ProductDraft).</summary>
    public class ProductDraftTests
    {
        private static ProductDraft Draft() => new(new ProductDetailDto
        {
            Id = 7, Name = "Biogesic", ProductCode = "10023", Barcode = null, ProductCategoryId = 3, CurrentCostPrice = 3.2m, MarkUpPercentage = 56.25m,
            CurrentSalePrice = 5m, LowStockCount = 50, DetailsVersion = 4, IsActive = true, CustomFields = { new() { CategoryFieldId = 9, Value = "500mg" } }
        });

        [Fact]
        public void AnEmptiedField_IsNoChange()
        {
            var draft = Draft();
            Assert.False(draft.Changed);
            draft.Product.Barcode = "";
            draft.Product.Note = "";
            Assert.False(draft.Changed);
            draft.Product.CustomFields[0].Value = "250mg";
            Assert.True(draft.Changed);
        }

        [Fact]
        public void APartialUpdate_HoldsOnlyWhatChanged()
        {
            var price = Draft();
            price.Product.CurrentSalePrice = 6;
            var sent = price.ToPartialUpdate();
            Assert.Null(sent.Details);
            Assert.Equal(6m, sent.SalePrice);
            Assert.Equal(4, sent.BaseDetailsVersion);

            var details = Draft();
            details.Product.Name = "Biogesic Tablet";
            sent = details.ToPartialUpdate();
            Assert.Null(sent.SalePrice);
            Assert.Equal(("Biogesic", "Biogesic Tablet", 50m), (sent.ProductName, sent.Details!.Name, sent.Details.LowStockCount));
        }

        [Fact]
        public void TheGenericNameAndBrand_AreOnlySentWhenTyped_SoTheyFollowTheNameUntilThen()
        {
            var draft = Draft();
            Assert.Null(draft.ToUpdate().GenericName);
            draft.Product.GenericName = "Paracetamol 500mg";
            Assert.True(draft.Changed);
            Assert.Equal(("Paracetamol 500mg", (string?)null), (draft.ToUpdate().GenericName, draft.ToUpdate().BrandName));

            var emptied = new ProductDraft(new ProductDetailDto { Id = 7, Name = "Losartan 50mg (Angel)", GenericName = "Losartan 50mg", BrandName = "Angel" });
            emptied.Product.BrandName = null;
            Assert.Equal(((string?)null, ""), (emptied.ToPartialUpdate().Details!.GenericName, emptied.ToPartialUpdate().Details!.BrandName));
        }

        [Fact]
        public void AFullUpdate_SaysWhichPriceWasOnTheScreen()
        {
            var draft = Draft();
            draft.Product.CurrentSalePrice = 6;
            Assert.Equal((5m, 6m), (draft.ToUpdate().BaseSalePrice!.Value, draft.ToUpdate().CurrentSalePrice!.Value));
            // Nothing typed there: the two are the same, so the server leaves the price alone.
            Assert.Equal(5m, Draft().ToUpdate().BaseSalePrice);
            Assert.Equal(0m, new ProductDraft(new ProductDetailDto()).ToUpdate().BaseSalePrice);
        }

        [Fact]
        public void OnlyWhatLoyverseKeeps_IsWarnedAbout()
        {
            var draft = Draft();
            draft.Product.Note = "Fast moving";
            draft.Product.Description = "For fever";
            draft.Product.WholesalePrice = 4;
            Assert.False(draft.LoyverseReplacesIt);
            draft.Product.Barcode = "4800153130012"; // the sync keeps it while Loyverse has none
            Assert.False(draft.LoyverseReplacesIt);
            draft.Product.CurrentSalePrice = 6;
            Assert.True(draft.LoyverseReplacesIt);

            var another = new ProductDraft(new ProductDetailDto { Name = "Biogesic", Barcode = "4800153130012" });
            another.Product.Barcode = "4800153130029";
            Assert.True(another.LoyverseReplacesIt);
        }
    }
}
