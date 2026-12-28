using Mercurius.Repo.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Mercurius.Tests.Integration
{
    // The SetUsualSuppliers migration: where the items of DM's shop are usually bought.
    public class UsualSuppliersTests : IDisposable
    {
        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        private readonly MercuriusDbContext _context;

        public UsualSuppliersTests()
        {
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
        }

        public void Dispose()
        {
            _context.Dispose();
            _connection.Dispose();
        }

        private List<string> Read(string sql) => _context.Database.SqlQueryRaw<string>(sql).ToList();

        [Fact]
        public void EachCategoryGetsItsSupplier_AndWhatNorvicDeliveredIsNorvics()
        {
            var migrator = _context.GetService<IMigrator>();
            var all = _context.Database.GetMigrations().ToList();
            var migration = all.Single(m => m.EndsWith("_SetUsualSuppliers"));
            var before = all[all.IndexOf(migration) - 1];
            migrator.Migrate(before);
            // DM's business (91), and one without Loyverse (92) with a Norvic of its own.
            _context.Database.ExecuteSqlRaw("""
                INSERT INTO Tenants (Id, Name, IsActive, CreatedDate, VatRate, ShowVat) VALUES (91, 'PNB', 1, '2026-01-01', '12', 1), (92, 'B', 1, '2026-01-01', '12', 1);
                INSERT INTO IntegrationSettings (TenantId, Provider, UpdatedUtc) VALUES (91, 'Loyverse', '2026-12-01'), (91, 'Gemini', '2026-12-01'), (92, 'Gemini', '2026-12-01');
                INSERT INTO Suppliers (Id, TenantId, Name, IsActive) VALUES (1, 91, 'Norvic Drugs', 1), (2, 91, 'OCSI', 1), (3, 92, 'Norvic Drugs', 1);
                """);
            string[] categories = ["Branded Cap/Tab", "Branded - Norvic", "Generic Syrup/BIO", "Medical supplies - RK", "Medical Supplies", "Milk", "Diapers", "Beverages", "Grocery",
                "Cosmetics", "Tissue/Wipes/Cotton", "Sanitary Napkins", "Alcohol"];
            foreach (var (name, i) in categories.Select((name, i) => (name, i)))
                _context.Database.ExecuteSql($"INSERT INTO ProductCategories (Id, TenantId, Name, IsActive, CreatedBy, CreatedDate) VALUES ({i + 1}, 91, {name}, 1, '', '2026-01-01'), ({i + 101}, 92, {name}, 1, '', '2026-01-01')");
            foreach (var (id, name, category) in new[] { (1, "Biogesic", 1), (2, "Kojie San", 10), (3, "Nivea", 10) })
                _context.Database.ExecuteSql($"""
                    INSERT INTO Products (Id, TenantId, SyncId, Name, ProductCode, ProductCategoryId, IsActive, CreateDate, CreatedBy, CurrentStock, LowStockCount, MarkUpPercentage, Version, DetailsVersion)
                    VALUES ({id}, 91, {Guid.NewGuid()}, {name}, {name}, {category}, 1, '2026-01-01', '', 0, 0, 0, 0, 0)
                    """);
            foreach (var product in new[] { 1, 2 }) // on Norvic's receipt
                _context.Database.ExecuteSql($"""
                    INSERT INTO ReceiptNames (TenantId, SupplierId, ReceiptText, NormalizedText, ProductId, TimesConfirmed, CreatedUtc, LastConfirmedUtc, IsActive)
                    VALUES (91, 1, {$"R{product}"}, {$"r{product}"}, {product}, 1, '2026-12-21', '2026-12-21', 1)
                    """);

            migrator.Migrate(migration);
            Assert.Equal(["Branded Cap/Tab: Norvic Drugs", "Branded - Norvic: Norvic Drugs", "Generic Syrup/BIO: RK Pharma", "Medical supplies - RK: RK Pharma", "Medical Supplies: -", "Milk: OCSI",
                "Diapers: FCC", "Beverages: FCC", "Grocery: FCC", "Cosmetics: FCC", "Tissue/Wipes/Cotton: FCC", "Sanitary Napkins: FCC", "Alcohol: -"],
                Read("SELECT c.Name || ': ' || COALESCE(s.Name, '-') AS Value FROM ProductCategories c LEFT JOIN Suppliers s ON s.Id = c.SupplierId AND s.TenantId = c.TenantId WHERE c.TenantId = 91 ORDER BY c.Id"));
            // Only what doesn't come from its category's supplier has one of its own.
            Assert.Equal(["Biogesic: -", "Kojie San: 1", "Nivea: -"], Read("SELECT Name || ': ' || COALESCE(SupplierId, '-') AS Value FROM Products ORDER BY Id"));
            Assert.Equal(["FCC", "Norvic Drugs", "OCSI", "RK Pharma"], Read("SELECT Name AS Value FROM Suppliers WHERE TenantId = 91 ORDER BY Name"));
            Assert.Equal(["Norvic Drugs"], Read("SELECT Name AS Value FROM Suppliers WHERE TenantId = 92"));
            Assert.Empty(Read("SELECT Name AS Value FROM ProductCategories WHERE TenantId = 92 AND SupplierId IS NOT NULL"));

            migrator.Migrate(before);
            Assert.Empty(Read("SELECT Name AS Value FROM ProductCategories WHERE SupplierId IS NOT NULL UNION SELECT Name FROM Products WHERE SupplierId IS NOT NULL"));
        }
    }
}
