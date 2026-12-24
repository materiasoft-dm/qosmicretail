using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.GCash;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Tests.Products
{
    /// <summary>"Add low stock items" on a purchase order: which items, and how many of each.</summary>
    public sealed class LowStockTests : IDisposable
    {
        private const int Business = TestTenantContext.DefaultTenantId;
        private const int Completed = (int)StatusCollection.InvoiceStatus.Completed, Deleted = (int)StatusCollection.InvoiceStatus.Deleted;

        private readonly SqliteConnection _connection;
        private readonly MercuriusDbContext _context;
        private readonly EfUnitOfWork _uow;

        public LowStockTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _uow = new EfUnitOfWork(_context, TestTenantContext.Instance);
            foreach (var status in new[] { Completed, Deleted }) Add(new InvoiceStatus { Id = status, Name = status.ToString(), CssClass = "" });
            Add(new Supplier { TenantId = Business, Name = "Zuellig", IsActive = true });
            Add(new RefundReason { TenantId = Business, Name = "Wrong item", IsActive = true });
        }

        public void Dispose()
        {
            _uow.Dispose();
            _context.Dispose();
            _connection.Dispose();
        }

        private T Add<T>(T row) where T : class
        {
            _context.Add(row);
            _context.SaveChanges();
            return row;
        }

        private Product Item(string name, decimal stock, decimal warning = 0, bool active = true, byte? gcash = null) => Add(new Product
        {
            TenantId = Business, Name = name, ProductCode = name, CurrentStock = stock, LowStockCount = warning, CurrentCostPrice = 4, IsActive = active, GCashKind = gcash
        });

        private InvoiceItem Sell(Product product, decimal quantity, int daysAgo = 1, int status = Completed)
        {
            var sale = Add(new Invoice { TenantId = Business, InvoiceNumber = Guid.NewGuid().ToString("N"), InvoiceDate = DateTime.UtcNow.AddDays(-daysAgo), StatusId = status });
            return Add(new InvoiceItem { TenantId = Business, InvoiceId = sale.Id, ProductId = product.Id, Quantity = quantity, SalePrice = 5, StatusId = status });
        }

        private void Order(Product product, decimal quantity, string status, int daysAgo = 1, decimal? received = null, bool active = true) => Add(new PurchaseOrder
        {
            TenantId = Business, SupplierId = 1, OrderNumber = Guid.NewGuid().ToString("N"), Status = status, OrderDate = DateTime.UtcNow.AddDays(-daysAgo), IsActive = active,
            Items = { new PurchaseOrderItem { TenantId = Business, ProductId = product.Id, Quantity = quantity, ReceivedQuantity = received } }
        });

        private async Task<string[]> LowAsync() => (await LowStockItems.GetAsync(_uow, seesCost: true, CancellationToken.None)).Select(i => i.ProductName).ToArray();

        [Fact]
        public async Task OnlyWhatSellsAndRunsOut_MostUrgentFirst()
        {
            Sell(Item("Lasts 6 days", stock: 6), 30);
            Sell(Item("Lasts 7 days", stock: 7), 30);
            Sell(Item("Sold out", stock: 0), 5);
            Sell(Item("At its warning", stock: 60, warning: 60), 30);
            Sell(Item("Oversold", stock: -4), 90);
            Item("Never sells", stock: 0, warning: 10);
            Sell(Item("Sold long ago", stock: 0), 50, daysAgo: 31);
            Sell(Item("Sale cancelled", stock: 0), 50, status: Deleted);
            Sell(Item("Not sold any more", stock: 0, active: false), 50);
            Sell(Item("GCash Cash-in", stock: 0, gcash: GCashItems.CashIn), 50);

            Assert.Equal(new[] { "Oversold", "Sold out", "Lasts 6 days", "At its warning" }, await LowAsync());
        }

        [Fact]
        public async Task RefundsAreTakenOffTheSales()
        {
            var line = Sell(Item("Returned", stock: 3), 30);
            Assert.Equal(new[] { "Returned" }, await LowAsync());
            Add(new InvoiceRefund
            {
                TenantId = Business, RefundNumber = "R-1", InvoiceId = line.InvoiceId, DateRefunded = DateTime.UtcNow, IsActive = true, Notes = "",
                InvoiceItemRefunds = { new InvoiceItemRefund { TenantId = Business, InvoiceItemId = line.Id, InvoiceId = line.InvoiceId, ProductId = line.ProductId, Quantity = 20, RefundReasonId = 1, DateRefunded = DateTime.UtcNow } }
            });
            Assert.Empty(await LowAsync()); // 10 sold a month: 3 last nine days
        }

        [Fact]
        public async Task WhatIsOnItsWay_IsNotOrderedAgain()
        {
            var item = Item("Biogesic", stock: 2);
            Sell(item, 60);
            async Task<LowStockItemDto?> ShownAsync() => (await LowStockItems.GetAsync(_uow, seesCost: true, CancellationToken.None)).SingleOrDefault();
            Assert.Equal(26, LowStock.ToOrder((await ShownAsync())!, 14)); // 2 a day for 14 days, less the 2 left

            Order(item, 5, "Draft");
            Order(item, 6, "OrderSent", received: 2);
            Order(item, 50, "ReceivedComplete", received: 50);
            Order(item, 50, "Draft", active: false); // discarded
            Order(item, 50, "Approved", daysAgo: 15); // delivered long ago: with Loyverse the delivery is entered there
            Assert.Equal((9m, 17), ((await ShownAsync())!.OnOrder, LowStock.ToOrder((await ShownAsync())!, 14)));

            Order(item, 10, "PendingApproval");
            Assert.Null(await ShownAsync());
        }

        [Fact]
        public async Task Costs_AreOnlyForWhoeverMaySeeThem()
        {
            Sell(Item("Biogesic", stock: 0), 10);
            Assert.Equal(4, (await LowStockItems.GetAsync(_uow, seesCost: true, CancellationToken.None)).Single().UnitCost);
            Assert.Null((await LowStockItems.GetAsync(_uow, seesCost: false, CancellationToken.None)).Single().UnitCost);
        }

        [Theory]
        [InlineData(0, 0, 30, 0, 7, 7)]
        [InlineData(0, 0, 30, 0, 14, 14)]
        [InlineData(3, 10, 30, 0, 14, 21)] // never below its own warning
        [InlineData(-8, 0, 30, 0, 14, 14)] // more sold than was counted in: the shelf is empty, not less than empty
        [InlineData(0, 0, 1, 0, 7, 1)] // at least one
        [InlineData(5, 5, 1, 0, 7, 1)]
        [InlineData(0, 0, 45, 4, 30, 41)]
        public void ToOrder_IsEnoughForThoseDays(int stock, int warning, int sold, int onOrder, int days, int expected) =>
            Assert.Equal(expected, LowStock.ToOrder(new LowStockItemDto { Stock = stock, Warning = warning, Sold = sold, OnOrder = onOrder }, days));
    }
}
