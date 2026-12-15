using System;
using System.Linq;
using System.Threading.Tasks;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Mercurius.Tests.Repositories
{
    /// <summary>
    /// MercuriusDbContext's tenant rules: rows of another business are invisible, a row added without
    /// a tenant takes the current one (also children added through a parent's collection), unique
    /// numbers are per business, and a save that links a row to another business's row is refused.
    /// </summary>
    public class TenantIsolationTests : IDisposable
    {
        private const int Mine = TestTenantContext.DefaultTenantId;
        private const int Theirs = 2;

        private readonly SqliteConnection _connection;
        private readonly MercuriusDbContext _context;

        public TenantIsolationTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _context.InvoiceStatuses.Add(new InvoiceStatus { Id = 1, Name = "Completed" });
            _context.SaveChanges();
        }

        public void Dispose()
        {
            _context.Dispose();
            _connection.Dispose();
        }

        private Product NewProduct(int tenant, string sku) => new()
        {
            TenantId = tenant, ProductCode = sku, Name = sku, IsActive = true, SyncId = Guid.NewGuid(), CreateDate = DateTime.UtcNow
        };

        private ProductCategory NewCategory(int tenant, string name) => new() { TenantId = tenant, Name = name, IsActive = true };

        [Fact]
        public async Task AnotherBusinessesRows_AreInvisible()
        {
            _context.Products.Add(NewProduct(Mine, "MINE"));
            _context.Products.Add(NewProduct(Theirs, "THEIRS"));
            await _context.SaveChangesAsync();

            var visible = await _context.Products.Select(p => p.ProductCode).ToListAsync();
            Assert.Equal(new[] { "MINE" }, visible);
            Assert.Equal(2, await _context.Products.IgnoreQueryFilters().CountAsync());
        }

        [Fact]
        public async Task ProductInAnotherBusinessesCategory_IsRefused()
        {
            var theirs = NewCategory(Theirs, "Their category");
            _context.ProductCategories.Add(theirs);
            await _context.SaveChangesAsync();

            var product = NewProduct(Mine, "X1");
            product.ProductCategoryId = theirs.Id;
            _context.Products.Add(product);
            await Assert.ThrowsAsync<CrossTenantReferenceException>(() => _context.SaveChangesAsync());
        }

        [Fact]
        public async Task ChangingAReference_ToAnotherBusinessesRow_IsRefused()
        {
            var mine = NewCategory(Mine, "My category");
            var theirs = NewCategory(Theirs, "Their category");
            _context.ProductCategories.AddRange(mine, theirs);
            var product = NewProduct(Mine, "X2");
            product.ProductCategory = mine;
            _context.Products.Add(product);
            await _context.SaveChangesAsync();

            product.ProductCategoryId = theirs.Id;
            await Assert.ThrowsAsync<CrossTenantReferenceException>(() => _context.SaveChangesAsync());
        }

        [Fact]
        public async Task OwnReferences_AndPlatformToolingForAnotherTenant_AreAllowed()
        {
            // Within one business: fine, including a category saved in the same call.
            var product = NewProduct(Mine, "X3");
            product.ProductCategory = NewCategory(Mine, "Same save");
            _context.Products.Add(product);
            await _context.SaveChangesAsync();

            // Rows created for another business that refer only to that business's rows (what
            // provisioning a new tenant does): fine.
            var theirCategory = NewCategory(Theirs, "Their own");
            _context.ProductCategories.Add(theirCategory);
            await _context.SaveChangesAsync();
            var theirProduct = NewProduct(Theirs, "T1");
            theirProduct.ProductCategoryId = theirCategory.Id;
            _context.Products.Add(theirProduct);
            await _context.SaveChangesAsync();
        }

        [Fact]
        public async Task RowsAddedWithoutATenant_TakeTheCurrentOne_IncludingChildren()
        {
            var product = NewProduct(Mine, "X4");
            _context.Products.Add(product);
            await _context.SaveChangesAsync();

            var invoice = new Invoice
            {
                InvoiceNumber = "INV-1", SyncId = Guid.NewGuid(), StatusId = 1, InvoiceDate = DateTime.UtcNow, InvoiceDueDate = DateTime.UtcNow,
                CreatedDate = DateTime.UtcNow, Notes = ""
            };
            invoice.InvoiceItems.Add(new InvoiceItem { ProductId = product.Id, Quantity = 1, StatusId = 1, SyncId = Guid.NewGuid() });
            _context.Invoices.Add(invoice);
            await _context.SaveChangesAsync();

            Assert.Equal(Mine, invoice.TenantId);
            Assert.All(invoice.InvoiceItems, i => Assert.Equal(Mine, i.TenantId));
            Assert.Single(await _context.InvoiceItems.ToListAsync());
        }

        [Fact]
        public async Task InvoiceNumbersAndSyncIds_AreUniquePerBusiness_NotSystemWide()
        {
            var shared = Guid.NewGuid();
            foreach (var tenant in new[] { Mine, Theirs })
            {
                var product = NewProduct(tenant, "LOY");
                product.SyncId = shared;   // the same Loyverse variant in two businesses
                _context.Products.Add(product);
                await _context.SaveChangesAsync();
                var invoice = new Invoice
                {
                    TenantId = tenant, InvoiceNumber = "LV-1-1001", SyncId = shared, StatusId = 1, InvoiceDate = DateTime.UtcNow,
                    InvoiceDueDate = DateTime.UtcNow, CreatedDate = DateTime.UtcNow, Notes = ""
                };
                invoice.InvoiceItems.Add(new InvoiceItem { TenantId = tenant, ProductId = product.Id, Quantity = 1, StatusId = 1, SyncId = shared });
                _context.Invoices.Add(invoice);
                await _context.SaveChangesAsync();
            }
            Assert.Equal(2, await _context.Invoices.IgnoreQueryFilters().CountAsync(i => i.InvoiceNumber == "LV-1-1001"));

            // Still unique within one business.
            _context.Invoices.Add(new Invoice
            {
                TenantId = Mine, InvoiceNumber = "LV-1-1001", SyncId = Guid.NewGuid(), StatusId = 1, InvoiceDate = DateTime.UtcNow,
                InvoiceDueDate = DateTime.UtcNow, CreatedDate = DateTime.UtcNow, Notes = ""
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => _context.SaveChangesAsync());
        }
    }
}
