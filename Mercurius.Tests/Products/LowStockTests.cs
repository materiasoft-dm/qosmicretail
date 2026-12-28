using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Loyverse;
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

        private Product Item(string name, decimal stock, decimal warning = 0, bool active = true, byte? gcash = null, int? soldOutDaysAgo = null) => Add(new Product
        {
            TenantId = Business, Name = name, ProductCode = name, CurrentStock = stock, LowStockCount = warning, CurrentCostPrice = 4, IsActive = active, GCashKind = gcash,
            SoldOutUtc = soldOutDaysAgo is int days ? DateTime.UtcNow.AddDays(-days) : null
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

        private async Task<string[]> LowAsync(int soldOutMonths = 3) => (await LowStockItems.GetAsync(_uow, seesCost: true, soldOutMonths, CancellationToken.None)).Select(i => i.ProductName).ToArray();

        [Fact]
        public async Task WhatSoldOutComesFirst_ThenWhatSellsAndRunsOut()
        {
            Sell(Item("Lasts 6 days", stock: 6), 30);
            Sell(Item("Lasts 7 days", stock: 7), 30);
            Sell(Item("Sold out", stock: 0), 5);
            Sell(Item("At its warning", stock: 60, warning: 60), 30);
            Sell(Item("Oversold", stock: -4), 90);
            Item("Never sells", stock: 0, warning: 10);
            Sell(Item("Sold long ago", stock: 0), 50, daysAgo: 100);
            Sell(Item("Sold 31 days ago, some left", stock: 1), 50, daysAgo: 31);
            Sell(Item("Sale cancelled", stock: 0), 50, status: Deleted);
            Sell(Item("Not sold any more", stock: 0, active: false), 50);
            Sell(Item("GCash Cash-in", stock: 0, gcash: GCashItems.CashIn), 50);

            Assert.Equal(new[] { "Oversold", "Sold out", "Lasts 6 days", "At its warning" }, await LowAsync());
        }

        [Fact]
        public async Task SoldOut_InTheMonthsChosen_NeverWhatWasNeverInStock()
        {
            Sell(Item("Sold out last week", stock: 0), 5, daysAgo: 7);
            Sell(Item("Sold out two months ago", stock: 0), 8, daysAgo: 61);
            Item("Sold out in Loyverse, two months ago", stock: 0, soldOutDaysAgo: 60);
            Item("Sold out in Loyverse, five months ago", stock: 0, soldOutDaysAgo: 150);
            Sell(Item("Written off in Loyverse after its last sale", stock: 0, soldOutDaysAgo: 40), 3, daysAgo: 100);
            Item("Never in stock", stock: 0, warning: 10);
            Item("In stock again", stock: 9, soldOutDaysAgo: 20);
            Order(Item("Sold out in Loyverse, on order", stock: 0, soldOutDaysAgo: 20), 2, "Draft");

            Assert.Equal(new[] { "Sold out last week" }, await LowAsync(soldOutMonths: 1));
            Assert.Equal(new[] { "Sold out two months ago", "Sold out last week", "Written off in Loyverse after its last sale", "Sold out in Loyverse, two months ago" }, await LowAsync());
            Assert.Equal("Sold out in Loyverse, five months ago", (await LowAsync(soldOutMonths: 6)).Last());
        }

        [Fact]
        public async Task SoldOut_CountsThe30DaysUpToTheLastSale()
        {
            var item = Item("Biogesic", stock: 0);
            Sell(item, 100, daysAgo: 85);
            Sell(item, 12, daysAgo: 60);
            var last = Sell(item, 18, daysAgo: 45);
            var refunded = Sell(item, 4, daysAgo: 40); // given back: not a sale
            Add(new InvoiceRefund
            {
                TenantId = Business, RefundNumber = "R-2", InvoiceId = refunded.InvoiceId, DateRefunded = DateTime.UtcNow, IsActive = true, Notes = "",
                InvoiceItemRefunds = { new InvoiceItemRefund { TenantId = Business, InvoiceItemId = refunded.Id, InvoiceId = refunded.InvoiceId, ProductId = item.Id, Quantity = 4, RefundReasonId = 1, DateRefunded = DateTime.UtcNow } }
            });

            var low = (await LowStockItems.GetAsync(_uow, seesCost: true, 3, CancellationToken.None)).Single();
            Assert.Equal(30, low.Sold);
            Assert.Equal(45, Math.Round((DateTime.UtcNow - low.SoldOutUtc!.Value).TotalDays));
            Assert.Equal(DateTimeKind.Utc, low.SoldOutUtc.Value.Kind);
            Assert.Equal(14, LowStock.ToOrder(low, 14)); // one a day
        }

        [Fact]
        public void Loyverse_SaysSinceWhenThereIsNone_NotForWhatNeverHadAny()
        {
            var (added, ranOut) = (new DateTime(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 3, 2, 0, 0, DateTimeKind.Utc));
            Guid soldOut = Guid.NewGuid(), neverHad = Guid.NewGuid(), inStock = Guid.NewGuid(), notEdited = Guid.NewGuid();
            LvStock Level(Guid variant, decimal count, DateTime changed) => new() { VariantId = variant, InStock = count, UpdatedAt = changed };
            var items = new List<LvItem> { new() { Variants = new[] { soldOut, neverHad, inStock }.Select(v => new LvVariant { VariantId = v, CreatedAt = added }).ToList() } };
            // An automatic sync only gets the items that were edited, but the stock of all that changed.
            var levels = new List<LvStock> { Level(soldOut, 0, ranOut), Level(neverHad, 0, added.AddSeconds(1)), Level(inStock, 5, ranOut), Level(notEdited, -2, ranOut) };

            var found = LoyverseSyncService.SoldOut(items, levels.ToDictionary(l => l.VariantId, l => l.InStock!.Value), LoyverseSyncService.StockChanges(items, levels));
            Assert.Equal(new Dictionary<Guid, DateTime> { [soldOut] = ranOut, [notEdited] = ranOut }, found);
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
            async Task<LowStockItemDto?> ShownAsync() => (await LowStockItems.GetAsync(_uow, seesCost: true, 3, CancellationToken.None)).SingleOrDefault();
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
            Assert.Equal(4, (await LowStockItems.GetAsync(_uow, seesCost: true, 3, CancellationToken.None)).Single().UnitCost);
            Assert.Null((await LowStockItems.GetAsync(_uow, seesCost: false, 3, CancellationToken.None)).Single().UnitCost);
        }

        [Theory]
        [InlineData(0, 0, 30, 0, 7, 7)]
        [InlineData(0, 0, 30, 0, 14, 14)]
        [InlineData(3, 10, 30, 0, 14, 21)] // never below its own warning
        [InlineData(-8, 0, 30, 0, 14, 14)] // more sold than was counted in: the shelf is empty, not less than empty
        [InlineData(0, 0, 1, 0, 7, 1)] // at least one
        [InlineData(5, 5, 1, 0, 7, 1)]
        [InlineData(0, 0, 0, 0, 30, 1)] // sold out, and nobody knows how fast it sold
        [InlineData(0, 0, 45, 4, 30, 41)]
        public void ToOrder_IsEnoughForThoseDays(int stock, int warning, int sold, int onOrder, int days, int expected) =>
            Assert.Equal(expected, LowStock.ToOrder(new LowStockItemDto { Stock = stock, Warning = warning, Sold = sold, OnOrder = onOrder }, days));

        [Theory]
        [InlineData(0, true)]
        [InlineData(14, true)]
        [InlineData(15, false)] // what was still missing of it isn't what came now
        [InlineData(-1, false)] // ordered after it came
        public void ADelivery_CanBeOfAnOrderOfTheTwoWeeksBefore(int daysBefore, bool expected)
        {
            var day = new DateTime(2026, 12, 27);
            Assert.Equal(expected, LowStock.CanArriveOn(day, day.AddDays(-daysBefore).AddHours(17)));
        }
    }
}
