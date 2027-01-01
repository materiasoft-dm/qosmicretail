using Mercurius.Client.Services;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Products;
using Mercurius.Shared.Sales;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Tests.Products
{
    /// <summary>What the search boxes for items find, with names as DM's shop has them in Loyverse.</summary>
    public class GenericSearchTests
    {
        private static bool Finds(string typed, string name)
        {
            var (generic, brand) = GenericNames.Split(name, name.Contains('(') ? "Generic Cap/Tab" : "Branded Cap/Tab");
            return new GenericSearch(typed).Finds(name, generic, brand);
        }

        [Theory]
        [InlineData("febuxostat", "Atenurix 40mg")]
        [InlineData("Febu 40", "Atenurix 40mg")]
        [InlineData("40MG  febuxostat", "Atenurix 40mg")]
        [InlineData("febuxostat 40 mg", "Atenurix 40mg")]
        [InlineData("atenurix febuxostat", "Atenurix 40mg")]
        [InlineData("paracetamol syrup", "Calpol 120mg Syrup 60ml")]
        [InlineData("ibuprofen", "Alaxan FR")]
        [InlineData("famotidine", "Kremil-S Advance")]
        [InlineData("vitamin c", "Ceelin 120ml")]
        [InlineData("vit c drops", "Ceelin Drops 15ml")]
        [InlineData("vitamin c", "Fern-C")]
        [InlineData("b complex", "Neurobion Tab")]
        [InlineData("b-complex", "Neurobion Tab")]
        [InlineData("multivitamins iron", "Stresstabs")]
        [InlineData("ferrous", "Sangobion Iron+ Capsule")]
        [InlineData("co-amoxiclav 625", "Augmentin 625mg")]
        [InlineData("co amoxiclav", "Augmentin 625mg")]
        [InlineData("coamoxiclav", "Augmentin 625mg")]
        [InlineData("amoxiclav", "Augmentin 625mg")]
        [InlineData("co-amox", "Augmentin 625mg")]
        [InlineData("co-amoxiclav 457", "Co-Amox 457mg/5ml 70ml (Clovimed)")]
        [InlineData("cephalexin", "Cefalexin 500mg (Cefablen)")]
        [InlineData("cefalexin", "Cephalexin 500mg (Cefablen)")]
        [InlineData("simethicone", "Restime Drops 40mg 10ml")]
        [InlineData("isdn", "Isosorbide Dinitrate 10mg (Isordil)")]
        [InlineData("isosorbide", "ISDN 10mg (Isordil)")]
        [InlineData("iodine", "Betadine Gargle 60ml")]
        [InlineData("natrasol losartan", "Losartan 50mg (Natrasol)")]
        [InlineData("losartan 50mg/12.5mg", "Losartan+HCTZ 50mg/12.5mg (Combizar)")]
        public void EveryTypedWord_BeginsAWordOfTheItem_ItsGenericNameOrItsBrand(string typed, string name) => Assert.True(Finds(typed, name));

        [Theory]
        [InlineData("febuxostat 80", "Atenurix 40mg")]
        [InlineData("febuxostat losartan", "Atenurix 40mg")]
        [InlineData("xostat", "Atenurix 40mg")]
        [InlineData("fe", "Atenurix 40mg")] // begins too many things
        [InlineData("40mg", "Atenurix 40mg")]
        [InlineData("40", "Atenurix 40mg")]
        [InlineData("5mg febuxostat", "Atenurix 25mg")]
        [InlineData("vitamin b", "Ceelin 120ml")]
        [InlineData("amoxicillin", "Augmentin 625mg")]
        [InlineData("strawberry", "Trust Condom")] // nobody knows what is in it: only its name is searched
        [InlineData("trust", "Trust Condom")]
        [InlineData("", "Atenurix 40mg")]
        [InlineData(" - ", "Atenurix 40mg")]
        public void NothingElseIsFound(string typed, string name) => Assert.False(Finds(typed, name));

        [Fact]
        public void TheServerAndTheDevicesOwnCatalog_FindTheSame_InTheSameOrder()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            using var context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(connection).Options, TestTenantContext.Instance);
            context.Database.EnsureCreated();
            const int tenant = TestTenantContext.DefaultTenantId;
            var categories = new[] { "Branded Cap/Tab", "Generic Cap/Tab", "Paracetamol for children", "School supplies" }.Select((name, at) => new ProductCategory { Id = at + 1, TenantId = tenant, Name = name }).ToList();
            context.AddRange(categories);
            foreach (var (name, category, sku, barcode) in new (string, int, string, string?)[]
            {
                ("Alaxan FR", 1, "10009", null), ("Atenurix 40mg", 1, "10001", "4800001"), ("Biogesic 500mg", 1, "10002", null), ("Calpol 120mg Syrup 60ml", 3, "10003", null), ("Febuxostat 40mg (Neogout)", 2, "10004", null),
                ("Febuxostat 80mg (Ambica)", 2, "10005", null), ("Furic 40mg", 1, "10006", "4800002"), ("Paracetamol 500mg (Rapidol)", 2, "10007", null), ("Notebook", 4, "FEB-1", null),
                ("Crayons", 4, "FEBUXOSTAT", null), ("Zinc Oxide 15g", 2, "10008", null)
            })
            {
                var (generic, brand) = GenericNames.Split(name, categories[category - 1].Name);
                context.Add(new Product { TenantId = tenant, Name = name, ProductCategoryId = category, ProductCode = sku, Barcode = barcode, GenericName = generic, BrandName = brand, IsActive = true });
            }
            context.SaveChanges();
            var onDevice = context.Products.Select(p => new OfflineProductDto
            {
                Id = p.Id, Name = p.Name, ProductCode = p.ProductCode, Barcode = p.Barcode, Category = p.ProductCategory.Name, GenericName = p.GenericName, BrandName = p.BrandName
            }).ToList();

            string Found(string? text, bool inCategories = false)
            {
                var server = context.Products.Search(text, categories: inCategories);
                var names = server.Select(p => p.Name).ToList();
                Assert.Equal(names.Count, server.Count());
                Assert.Equal(names, onDevice.Search(text, inCategories).Select(p => p.Name));
                return string.Join(", ", names.Select(n => n.Split(' ')[0]));
            }

            // What says it itself comes first, by name, then the other brands, and last what has more in it. "Crayons" has it as its SKU.
            Assert.Equal("Crayons, Febuxostat, Febuxostat, Atenurix, Furic", Found("febuxostat"));
            Assert.Equal("Febuxostat, Atenurix, Furic", Found("febuxostat 40mg"));
            Assert.Equal("Febuxostat, Atenurix, Furic", Found("  Febuxostat 40MG "));
            Assert.Equal("Atenurix, Febuxostat, Furic", Found("40 febuxostat")); // not as the name has it: all by the generic name
            Assert.Equal("Paracetamol, Biogesic, Calpol, Alaxan", Found("paracetamol"));
            Assert.Equal("Paracetamol, Biogesic, Calpol, Alaxan", Found("paracetamol", inCategories: true));
            Assert.Equal("Calpol", Found("children", inCategories: true));
            Assert.Equal("", Found("children"));
            Assert.Equal("Atenurix", Found("atenurix"));
            Assert.Equal("Febuxostat", Found("neogout"));
            Assert.Equal("Atenurix", Found("4800001"));
            Assert.Equal("Notebook", Found("feb-1"));
            Assert.Equal("Zinc", Found("zinc ox"));
            Assert.Equal("", Found("%"));
            Assert.Equal(11, Found(" ").Split(", ").Length);
            Assert.Equal(11, Found(null).Split(", ").Length);

            string OfServer(IQueryable<Product> products, string? text, string? code = null) => string.Join(", ", products.Search(text, code).Select(p => p.Name));
            Assert.Equal("Furic 40mg", OfServer(context.Products, "febuxostat", "4800002")); // a scan isn't typed text
            Assert.Equal("Febuxostat 40mg (Neogout), Febuxostat 80mg (Ambica)", OfServer(context.Products.Where(p => p.ProductCategoryId == 2), "febuxostat"));
            Assert.Equal("Febuxostat 40mg (Neogout)", context.Products.Search("febuxostat").Skip(1).Take(1).Single().Name);
        }
    }
}
