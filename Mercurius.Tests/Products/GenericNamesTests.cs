using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Products;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mercurius.Tests.Products
{
    /// <summary>The generic name and brand in an item's name, with names as DM's shop has them in Loyverse.</summary>
    public class GenericNamesTests
    {
        private const string Generics = "Generic Cap/Tab RK";

        [Theory]
        [InlineData("Losartan 50mg (Natrasol)", "Losartan 50mg", "Natrasol")]
        [InlineData("Metformin 500mg (SAPHORMIN/GLYCEMET)", "Metformin 500mg", "SAPHORMIN/GLYCEMET")]
        [InlineData("Amlodipine 5mg.(Hemlob)", "Amlodipine 5mg", "Hemlob")]
        [InlineData("Ambroxol 30mg/5ml Syrup (Bromux) 60ml", "Ambroxol 30mg/5ml Syrup 60ml", "Bromux")]
        [InlineData("Bisacodyl 5mg (DYLAX) - RK", "Bisacodyl 5mg", "DYLAX")]
        [InlineData("Doxycycline 100mg DOTHIX)", "Doxycycline 100mg", "DOTHIX")]
        [InlineData("Vitamin B Complex ( Nervesaph/Neuro-V)", "Vitamin B Complex", "Nervesaph/Neuro-V")]
        [InlineData("Furosemide 40mg", "Furosemide 40mg", null)]
        [InlineData("Gutbioflor", null, null)] // a brand, or not: the name doesn't say
        [InlineData("Symdex-D", "Paracetamol+Phenylpropanolamine+Chlorphenamine 325mg/25mg/2mg", "Symdex-D")] // looked up (KnownBrands)
        [InlineData("Symdex-D Forte", "Paracetamol+Phenylpropanolamine+Chlorphenamine 500mg/25mg/2mg", "Symdex-D Forte")]
        [InlineData("Symdex-D Syrup 60ml", "Paracetamol+Phenylpropanolamine+Chlorphenamine Syrup 125mg/6.25mg/0.5mg/5ml 60ml", "Symdex-D")]
        [InlineData("Symdex-Dry", null, null)]
        [InlineData("Clirnaze Nasal Spray (Sodium Chloride)", "Sodium Chloride Nasal Spray", "Clirnaze")] // the other way round
        [InlineData("Ferrous Sulfate 60ml", "Ferrous Sulfate 60ml", null)]
        [InlineData("Hot Water Bag 1000ml", null, null)]
        [InlineData("(Natrasol)", null, null)]
        [InlineData("", null, null)]
        public void Split_TakesTheBrandOutOfTheName(string name, string? generic, string? brand) => Assert.Equal((generic, brand), GenericNames.Split(name, Generics));

        [Theory]
        [InlineData("Branded Cap/Tab")]
        [InlineData(null)]
        public void Split_LeavesOtherCategoriesAlone(string? category) => Assert.Equal((null, null), GenericNames.Split("Trust Condom 50mg (Strawberry)", category));

        // Looked up (KnownBrands), so it doesn't matter which category the item is in.
        [Theory]
        [InlineData("Atenurix 40mg", "Febuxostat 40mg", "Atenurix")]
        [InlineData("Biogesic 120mg 60ml (2-6y.o)", "Paracetamol 120mg 60ml", "Biogesic")]
        [InlineData("Biogesic Drops 100mg 15ml", "Paracetamol 100mg Drops 15ml", "Biogesic")]
        [InlineData("Tempra syrup 60ml (1-5y.o)", "Paracetamol Syrup 60ml", "Tempra")]
        [InlineData("Betadine Antiseptic 7.5ml", "Povidone-Iodine 7.5ml", "Betadine")]
        [InlineData("Bactidol Ichy Cough Relief 50ml", "Ammonium Chloride+Diphenhydramine Syrup 125mg/12.5mg/5ml 50ml", "Bactidol")]
        [InlineData("Kremil S", "Aluminum Magnesium+Simeticone", "Kremil S")]
        [InlineData("Kremil-S Advance", "Famotidine+Calcium Carbonate+Magnesium Hydroxide", "Kremil-S Advance")] // something else under nearly the same name
        [InlineData("Neozep Forte", "Paracetamol+Phenylephrine+Chlorphenamine", "Neozep")]
        [InlineData("Neozep Forte + Zinc", "Paracetamol+Phenylephrine+Chlorphenamine+Zinc", "Neozep Forte")]
        [InlineData("Tempra Cool Fever (Kids)", null, null)] // a plaster
        [InlineData("Bactidol Extra Lozenges (Orange) 8s", null, null)]
        [InlineData("Betadine Feminine Wash 100ml", null, null)]
        [InlineData("Tempranillo", null, null)]
        public void Split_KnowsWhatIsInTheBrandedMedicines(string name, string? generic, string? brand)
        {
            foreach (var category in new[] { "Branded Cap/Tab", null }) Assert.Equal((generic, brand), GenericNames.Split(name, category));
        }

        [Theory]
        [InlineData("Atenurix 40mg", "Febuxostat 40mg", true)]
        [InlineData("Ceelin Plus Drops 15ml", "Ascorbic Acid+Zinc Drops 15ml", true)]
        [InlineData("Restime Chewable Tabs (SIMETICONE)", "Simeticone Chewable", false)]
        [InlineData("Losartan 50mg (Natrasol)", "Losartan 50mg", false)]
        [InlineData("Co-Amox 1g", "Co-Amoxiclav 1g", false)]
        [InlineData("Cetirizine (Alnix)", "Cetirizine 10 mg Tablet", false)]
        [InlineData("Biogesic", "", false)]
        [InlineData("Biogesic", null, false)]
        public void NotInName_IsWhatTheItemsOwnNameDoesntSay(string name, string? generic, bool shown) => Assert.Equal(shown ? generic : null, GenericNames.NotInName(name, generic));

        [Theory]
        [InlineData("Losartan 50mg", "LOSARTAN 50 mg.")]
        [InlineData("Cetirizine 10mg", "Cetirizine 10mg Tablet")]
        [InlineData("Mefenamic Acid 500mg Cap", "Mefenamic Acid Cap 500mg")]
        [InlineData("Cefaclor 125mg/5ml 60ml", "Cefaclor 125mg 60ml")]
        [InlineData("Clarithromycin 250mg Suspension 70ml", "Clarithromycin 250mg 70ml")]
        [InlineData("Montelukast + Levocetirizine 10/5mg", "Montelukast+Levocetirizine 10/5mg.")]
        [InlineData("Levothyroxine100mcg", "Levothyroxine 100mcg")]
        [InlineData("Isosorbide Mononitrare 30mg", "Isosorbide Mononitrate 30mg")]
        [InlineData("Co-Amox 312.5mg/5 mL 60mL", "Co-amoxiclav 312.5mg 60ml")]
        [InlineData("ISDN 10mg", "Isosorbide Dinitrate 10mg")]
        [InlineData("Hydrocortisone Cream 15 grams", "Hydrocortisone Cream 15g")]
        public void Key_IsTheSame_HoweverItIsWritten(string one, string other) => Assert.Equal(GenericNames.Key(one), GenericNames.Key(other));

        [Theory]
        [InlineData("Losartan 50mg", "Losartan 100mg")]
        [InlineData("Dexamethasone 500mcg", "Dexamethasone 50mcg")]
        [InlineData("Losartan 50mg", "Losartan+Hydrochlorothiazide 50mg")]
        [InlineData("Ambroxol 15mg", "Ambroxol 15mg Syrup")]
        [InlineData("Ascorbic Acid Syrup 60ml", "Ascorbic Acid Syrup 120ml")]
        [InlineData("Ascorbic Acid Syrup 60ml", "Ascorbic Acid Drops 60ml")]
        [InlineData("Clobetasol Cream 15g", "Clobetasol Ointment 15g")]
        [InlineData("Montelukast 5mg", "Montelukast 5mg Chewable")]
        [InlineData("Betahistine 8mg", "Betahistine 0.8mg")]
        public void Key_Differs_ForAnotherStrengthOrForm(string one, string other) => Assert.NotEqual(GenericNames.Key(one), GenericNames.Key(other));

        [Fact]
        public void TheFields_FollowTheName_UntilSomebodyTypesThem()
        {
            var item = new Product { Name = "Losartan 50mg (Angel)" };
            GenericNameFields.FollowName(item, null, Generics);
            Assert.Equal(("Losartan 50mg", "Angel"), (item.GenericName, item.BrandName));

            item.Name = "Losartan 100mg (Angel)";
            GenericNameFields.FollowName(item, "Losartan 50mg (Angel)", Generics);
            Assert.Equal(("Losartan 100mg", "Angel"), (item.GenericName, item.BrandName));

            item.BrandName = GenericNameFields.Typed(" "); // emptied
            item.Name = "Losartan 50mg (Angel)";
            GenericNameFields.FollowName(item, "Losartan 100mg (Angel)", Generics);
            Assert.Equal(("Losartan 100mg", ""), (item.GenericName, item.BrandName));
        }

        [Fact]
        public async Task ItemsFromBefore_AreFilledInOnce_InEveryBusiness_AndNothingElseIsTouched()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            using var context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(connection).Options, TestTenantContext.Instance);
            context.Database.EnsureCreated();
            const int one = TestTenantContext.DefaultTenantId, two = one + 1;
            context.AddRange(new ProductCategory { Id = 1, TenantId = one, Name = Generics }, new ProductCategory { Id = 2, TenantId = one, Name = "Branded" },
                new CategoryField { Id = 1, TenantId = one, CategoryId = 2, FieldName = GenericNames.CategoryField }, new CategoryField { Id = 2, TenantId = one, CategoryId = 2, FieldName = "Strength" });
            context.SaveChanges();
            var items = new (int Category, string Name, string? Generic, string? Brand, string? FilledGeneric, string? FilledBrand)[]
            {
                (1, "Losartan 50mg (Angel)", null, null, "Losartan 50mg", "Angel"),
                (1, "Losartan 50mg (Goztan)", "", null, "", null), // emptied by somebody
                (2, "Tempra 500mg (Adult)", null, null, "Paracetamol 500mg", "Tempra"),
                (2, "Trust Condom 50mg (Strawberry)", null, null, null, null),
                (1, "Gutbioflor", null, null, null, null),
                (1, "Clirnaze Nasal Spray (Sodium Chloride)", "Clirnaze Nasal Spray", "Sodium Chloride", "Sodium Chloride Nasal Spray", "Clirnaze"),
                (2, "Calpol 250mg", "Paracetamol for children", null, "Paracetamol for children", null), // typed
                (2, "Lotencin", null, null, "Terazosin", null) // in the category's own field for it
            };
            context.AddRange(items.Select((i, at) => new Product { Id = at + 1, TenantId = one, ProductCategoryId = i.Category, Name = i.Name, ProductCode = i.Name, GenericName = i.Generic, BrandName = i.Brand }));
            context.SaveChanges();
            context.AddRange(new ProductField { ProductId = items.Length, CategoryFieldId = 1, Value = "Terazosin" }, new ProductField { ProductId = items.Length, CategoryFieldId = 2, Value = "5mg" });
            context.SaveChanges();
            context.Database.ExecuteSql($"UPDATE Products SET Version = 7");
            context.Database.ExecuteSql($"INSERT INTO ProductCategories (Id, TenantId, Name, IsActive, CreatedDate, CreatedBy) VALUES (3, {two}, 'Generic Syrup', 1, '2026-01-01', '')");
            context.Database.ExecuteSql($"UPDATE Products SET TenantId = {two}, ProductCategoryId = 3 WHERE Id = 1");
            context.ChangeTracker.Clear();

            for (var start = 0; start < 2; start++) await GenericNameFields.FillInAsync(context, NullLogger.Instance);

            var filled = context.Products.IgnoreQueryFilters().OrderBy(p => p.Id).Select(p => new { p.GenericName, p.BrandName, p.Version }).ToList();
            Assert.Equal(items.Select(i => (i.FilledGeneric, i.FilledBrand)), filled.Select(i => (i.GenericName, i.BrandName)));
            Assert.All(filled, i => Assert.Equal(7, i.Version));
        }
    }
}
