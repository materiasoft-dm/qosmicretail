using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Loyverse;
using Mercurius.Services.Notifications;
using Mercurius.Shared.Adjustments;
using Mercurius.Shared.Notifications;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Tests.Notifications
{
    /// <summary>What the bell lists: only what the person can act on, and nothing that has been dealt with.</summary>
    public sealed class BellTests : IDisposable
    {
        private const int Business = TestTenantContext.DefaultTenantId;
        private static readonly Guid Owner = Guid.NewGuid(), Ghen = Guid.NewGuid();

        private readonly SqliteConnection _connection;
        private readonly MercuriusDbContext _context;
        private readonly EfUnitOfWork _uow;
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly Product _product;
        private readonly AdjustmentReason _reason;

        public BellTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _uow = new EfUnitOfWork(_context, TestTenantContext.Instance);

            _context.Users.Add(new MercuriusUser { Id = Ghen.ToString(), UserName = "shop\\ghen", FirstName = "Ghen", LastName = "Cruz", TenantId = Business });
            _product = Add(new Product { TenantId = Business, Name = "Biogesic", ProductCode = "10023", CurrentStock = 20, CurrentSalePrice = 5, IsActive = true });
            _reason = Add(new AdjustmentReason { TenantId = Business, Name = "Broken", IsInbound = false, IsActive = true });
        }

        public void Dispose()
        {
            _cache.Dispose();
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

        private StockChange Ask(decimal difference, string status = StockChangeStatus.Waiting, DateTime? decided = null, string? answer = null) => Add(new StockChange
        {
            TenantId = Business, ProductId = _product.Id, ReasonId = _reason.Id, Status = status, Difference = difference, StockSeen = 20, Note = "Fell off the shelf",
            RequestedAt = DateTime.UtcNow.AddMinutes(-5), RequestedBy = Ghen, DecidedAt = decided, DecidedBy = decided == null ? null : Owner, DecisionNote = answer
        });

        private Task<NotificationsDto> BellOfAsync(Guid user, params string[] pages) => BellOfAsync(user, fresh: false, pages);

        private Task<NotificationsDto> BellOfAsync(Guid user, bool fresh, params string[] pages) => new Bell(_uow, _cache).GetAsync(new ClaimsPrincipal(new ClaimsIdentity(
            pages.Select(p => new Claim(MercuriusClaimTypes.AccessPages, p)).Append(new Claim(ClaimTypes.NameIdentifier, user.ToString()))
                .Append(new Claim(MercuriusClaimTypes.TenantId, Business.ToString())), "Test")), fresh, CancellationToken.None);

        [Fact]
        public async Task StockChanges_WaitForWhoeverMayApprove_UntilSomeoneDecides()
        {
            var change = Ask(-3);
            var one = Assert.Single((await BellOfAsync(Owner, P.ADJUSTMENTS_APPROVE)).Items);
            Assert.Equal(("Stock change to approve", "Ghen Cruz: Biogesic, 20 to 17. Broken: Fell off the shelf", "stock-approvals", 1), (one.Title, one.Text, one.Link, one.Count));

            Ask(5);
            var two = Assert.Single((await BellOfAsync(Owner, P.ADJUSTMENTS_APPROVE)).Items);
            Assert.Equal(("2 stock changes to approve", "Ghen Cruz: Biogesic", 2), (two.Title, two.Text, two.Count));

            // Nobody else hears of them, not even whoever asked, until they are decided.
            Assert.Empty((await BellOfAsync(Owner, P.NEWSALE_CREATE, P.PRODUCTS_EDIT)).Items);
            Assert.Empty((await BellOfAsync(Ghen, P.ADJUSTMENTS_REQUEST)).Items);

            change.Status = StockChangeStatus.Approved;
            change.DecidedAt = DateTime.UtcNow;
            _context.SaveChanges();
            Assert.Equal(1, Assert.Single((await BellOfAsync(Owner, P.ADJUSTMENTS_APPROVE)).Items).Count);
        }

        [Fact]
        public async Task Answers_GoToWhoeverAsked_ForThreeDays()
        {
            Ask(-3, StockChangeStatus.Declined, DateTime.UtcNow.AddHours(-1), "Count again please");
            Ask(2, StockChangeStatus.Approved, DateTime.UtcNow.AddHours(-2));
            Ask(1, StockChangeStatus.Approved, DateTime.UtcNow.AddDays(-4));
            Ask(4, StockChangeStatus.Withdrawn, DateTime.UtcNow.AddHours(-1)); // taken back by Ghen

            var answers = (await BellOfAsync(Ghen, P.ADJUSTMENTS_REQUEST)).Items;
            Assert.Equal(new[] { "Your stock change was declined", "Your stock change was approved" }, answers.Select(a => a.Title));
            Assert.Equal(new[] { "Biogesic, -3. Count again please", "Biogesic, +2" }, answers.Select(a => a.Text));
            Assert.All(answers, a => Assert.True(a.IsAnswer));
            Assert.Empty((await BellOfAsync(Owner, P.ADJUSTMENTS_REQUEST)).Items);
        }

        [Fact]
        public async Task OrdersAndCounts_WaitForTheirApprovers()
        {
            var supplier = Add(new Supplier { TenantId = Business, Name = "Zuellig", IsActive = true });
            var order = Add(new PurchaseOrder { TenantId = Business, SupplierId = supplier.Id, OrderNumber = "PO-1", Status = "PendingApproval" });
            Add(new PurchaseOrder { TenantId = Business, SupplierId = supplier.Id, OrderNumber = "PO-2", Status = "Draft" });
            Add(new PurchaseOrder { TenantId = Business, SupplierId = supplier.Id, OrderNumber = "PO-3", Status = "PendingApproval", OrderDate = DateTime.UtcNow.AddDays(-31) }); // forgotten
            Add(new StockCountSheet { TenantId = Business, Period = "2026-12", Status = StockCountSheet.Submitted, SubmittedAt = DateTime.UtcNow, SubmittedBy = Ghen });
            Add(new StockCountSheet { TenantId = Business, Period = "2026-11", Status = StockCountSheet.Draft });

            var waiting = (await BellOfAsync(Owner, P.PURCHASE_ORDERS_APPROVE, P.STOCK_COUNT_APPROVE)).Items;
            Assert.Equal(new[] { ("Stock count to approve", "December 2026, submitted by Ghen Cruz", "stock-count?month=2026-12"), ("Purchase order to approve", "Zuellig, PO-1", $"purchase-orders/{order.Id}") },
                waiting.Select(w => (w.Title, w.Text, w.Link)));
            Assert.Empty((await BellOfAsync(Ghen, P.PURCHASE_ORDERS_LIST, P.STOCK_COUNT)).Items);
        }

        [Fact]
        public async Task LoyverseSync_IsMentionedOnceItKeepsFailing()
        {
            var shop = Add(new IntegrationSetting { TenantId = Business, Provider = LoyverseSyncService.Provider, LastSyncUtc = DateTime.UtcNow.AddMinutes(-20), LastError = "Loyverse didn't answer." });
            Assert.Empty((await BellOfAsync(Owner, P.CONFIG_LOYVERSE_SYNC)).Items);

            shop.LastSyncUtc = DateTime.UtcNow.AddHours(-2);
            _context.SaveChanges();
            var bell = await BellOfAsync(Owner, P.CONFIG_LOYVERSE_SYNC);
            Assert.Equal(("The Loyverse sync isn't working", "Loyverse didn't answer."), (Assert.Single(bell.Items).Title, bell.Items[0].Text));
            Assert.Equal(shop.LastSyncUtc, bell.LoyverseSyncedUtc);

            // An open dashboard reloads after a sync, but only whoever may sync is told that it fails.
            var dashboard = await BellOfAsync(Ghen, P.HOME_PAGE);
            Assert.Empty(dashboard.Items);
            Assert.NotNull(dashboard.LoyverseSyncedUtc);
        }

        [Fact]
        public async Task LowStock_IsCountedAgainOnlyWhenTheBellIsOpened()
        {
            Add(new InvoiceStatus { Id = (int)StatusCollection.InvoiceStatus.Completed, Name = "Completed", CssClass = "" });
            Assert.Empty((await BellOfAsync(Owner, P.PURCHASE_ORDERS_CREATE)).Items);

            var sale = Add(new Invoice { TenantId = Business, InvoiceNumber = "INV-1", InvoiceDate = DateTime.UtcNow, StatusId = (int)StatusCollection.InvoiceStatus.Completed });
            Add(new InvoiceItem { TenantId = Business, InvoiceId = sale.Id, ProductId = _product.Id, Quantity = 100, SalePrice = 5, StatusId = sale.StatusId });
            Assert.Empty((await BellOfAsync(Owner, P.PURCHASE_ORDERS_CREATE)).Items);
            var low = Assert.Single((await BellOfAsync(Owner, fresh: true, P.PURCHASE_ORDERS_CREATE)).Items);
            // Not work that waits, so it doesn't add to the number on the bell.
            Assert.Equal(("1 item is running low", "Biogesic", 0), (low.Title, low.Text, low.Count));
            Assert.Single((await BellOfAsync(Owner, P.PURCHASE_ORDERS_CREATE)).Items);
        }

        [Fact]
        public void Names_SaysHowManyMore()
        {
            Assert.Equal("Ana", Bell.Names(["Ana", "Ana"]));
            Assert.Equal("Ana and Ben", Bell.Names(["Ana", "Ben"]));
            Assert.Equal("Ana, Ben and 2 more", Bell.Names(["Ana", "Ben", "Cris", "Dan", "Ana"]));
        }
    }
}
