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
            context.AddRange(new ProductCategory { Id = 1, TenantId = one, Name = Generics }, new ProductCategory { Id = 2, TenantId = one, Name = "Branded" });
            context.SaveChanges();
            context.Database.ExecuteSql($"INSERT INTO ProductCategories (Id, TenantId, Name, IsActive, CreatedDate, CreatedBy) VALUES (3, {two}, 'Generic Syrup', 1, '2026-01-01', '')");
            foreach (var (id, category, name) in new[] { (1, 1, "Losartan 50mg (Angel)"), (2, 1, "Losartan 50mg (Goztan)"), (3, 2, "Tempra 500mg (Adult)"), (4, 1, "Gutbioflor"), (5, 1, "Clirnaze Nasal Spray (Sodium Chloride)") })
                context.Add(new Product { Id = id, TenantId = one, ProductCategoryId = category, Name = name, ProductCode = name, GenericName = id == 2 ? "" : id == 5 ? "Clirnaze Nasal Spray" : null, BrandName = id == 5 ? "Sodium Chloride" : null });
            context.SaveChanges();
            context.Database.ExecuteSql($"UPDATE Products SET Version = 7");
            context.ChangeTracker.Clear();

            for (var start = 0; start < 2; start++) await GenericNameFields.FillInAsync(context, NullLogger.Instance);

            var items = context.Products.OrderBy(p => p.Id).Select(p => new { p.GenericName, p.BrandName, p.Version }).ToList();
            Assert.Equal(new (string?, string?)[] { ("Losartan 50mg", "Angel"), ("", null), (null, null), (null, null), ("Sodium Chloride Nasal Spray", "Clirnaze") }, items.Select(i => (i.GenericName, i.BrandName)));
            Assert.All(items, i => Assert.Equal(7, i.Version));
        }
    }
}
