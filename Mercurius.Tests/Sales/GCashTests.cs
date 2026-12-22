using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Controllers.Api;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.GCash;
using Mercurius.Shared.Invoices;
using Mercurius.Shared.Sales;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Mercurius.Tests.Sales
{
    /// <summary>
    /// The GCash wallet and the cash drawer, worked out from sales, cash-ins, cash-outs, refunds and the
    /// entries typed on the GCash page (GCashLedger), driven through the real checkout and refund controllers.
    /// </summary>
    public class GCashTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly MercuriusDbContext _context;
        private readonly IUnitOfWork _uow;
        private readonly BatchPricingService _batches = new();
        private readonly int _branch;
        private static readonly Guid Cashier = Guid.NewGuid();

        public GCashTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _uow = new EfUnitOfWork(_context, TestTenantContext.Instance);
            foreach (var status in Enum.GetValues<StatusCollection.InvoiceStatus>())
                _context.InvoiceStatuses.Add(new InvoiceStatus { Id = (int)status, Name = status.ToString(), CssClass = "" });
            _context.SaveChanges();
            _branch = 0; // no branch set up: everything is recorded against 0
        }

        public void Dispose()
        {
            _uow.Dispose();
            _context.Dispose();
            _connection.Dispose();
        }

        private static ClaimsPrincipal As(Guid user, params string[] pages) => new(new ClaimsIdentity(
            pages.Select(p => new Claim(MercuriusClaimTypes.AccessPages, p))
                .Append(new Claim(ClaimTypes.NameIdentifier, user.ToString())).Append(new Claim(ClaimTypes.Name, "cashier@test")), "Test"));

        private static T With<T>(T controller, ClaimsPrincipal user) where T : ControllerBase
        {
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } };
            return controller;
        }

        private GCashApiController Api(Guid? user = null, params string[] pages) =>
            With(new GCashApiController(_uow, null!, null!, null!), As(user ?? Cashier, pages));

        private async Task<Product> ProductAsync(string name, decimal price, int? kind = null, decimal stock = 0)
        {
            var product = new Product
            {
                Name = name, ProductCode = name, CurrentSalePrice = price, CurrentCostPrice = price / 2, CurrentStock = stock, IsActive = true, GCashKind = kind
            };
            await _uow.Repository<Product>().AddAsync(product);
            await _uow.SaveChangesAsync();
            return product;
        }

        private async Task<Invoice> SellAsync(string method, params (Product Product, decimal Amount)[] lines)
        {
            var id = Guid.NewGuid();
            var result = await With(new SalesApiController(_uow, new SaleRecorder(_batches)), As(Cashier)).Checkout(new CheckoutRequest
            {
                SyncId = id, PaymentMethod = method, AmountReceived = lines.Sum(l => l.Amount),
                Items = lines.Select(l => new CartLineRequest { ProductId = l.Product.Id, Quantity = 1, UnitPrice = l.Amount }).ToList()
            });
            Assert.IsType<OkObjectResult>(result);
            return _context.Invoices.Single(i => i.SyncId == id);
        }

        private Task<IActionResult> EnterAsync(string kind, decimal amount, DateTime? at = null, Guid? id = null, Guid? user = null, string account = GCashAccounts.Wallet) =>
            Api(user, GCashRules.Permissions).AddEntry(new SaveGCashEntryRequest { SyncId = id ?? Guid.NewGuid(), Account = account, Kind = kind, Amount = amount, AtUtc = at, Note = "Owner" });

        private GCashPageDto Today() => new GCashLedger(_uow).Day(_branch, DateTime.UtcNow.Date, TimeSpan.Zero, GCashRules.Permissions);

        [Theory]
        [InlineData("GCash Cash-in", GCashItems.CashIn)]
        [InlineData("GCASH CASH IN", GCashItems.CashIn)]
        [InlineData("Cash-in (G-Cash)", GCashItems.CashIn)]
        [InlineData("Gcash cashin", GCashItems.CashIn)]
        [InlineData("GCash Cash-out", GCashItems.CashOut)]
        [InlineData("GCash Fee", GCashItems.Fee)]
        [InlineData("GCash cash-in fee (501-1000)", GCashItems.Fee)]
        [InlineData("GCash In-store promo", null)]
        [InlineData("Cash in transit bag", null)]
        [InlineData("Paracetamol 500mg", null)]
        public void ItemName_TellsItsKind(string name, int? kind) => Assert.Equal(kind, GCashItems.FromName(name));

        [Fact]
        public void Fee_IsTheFirstBracketThatCoversTheAmount()
        {
            var table = new List<GCashFeeBracketDto> { new() { UpTo = 1000, Fee = 15 }, new() { UpTo = 500, Fee = 10 } };
            Assert.Equal(10, GCashItems.FeeFor(500, table));
            Assert.Equal(15, GCashItems.FeeFor(500.01m, table));
            Assert.Null(GCashItems.FeeFor(1001, table));
        }

        [Fact]
        public async Task Wallet_FollowsSalesCashInsCashOutsAndWithdrawals()
        {
            var cashIn = await ProductAsync("in", 0, GCashItems.CashIn);
            var cashOut = await ProductAsync("out", 0, GCashItems.CashOut);
            var fee = await ProductAsync("fee", 0, GCashItems.Fee);
            var medicine = await ProductAsync("med", 120, stock: 50);

            // Paid by GCash before tracking started: must not count.
            await SellAsync("GCash", (medicine, 120));
            Assert.Null(Today().Balance);
            await EnterAsync(GCashEntryKinds.Check, 5000);
            Assert.Equal(5000, Today().Balance);

            await SellAsync("GCash", (medicine, 120));                    // wallet +120
            await SellAsync("Cash", (medicine, 120));                     // drawer +120
            await SellAsync("Card", (medicine, 120));                     // neither
            await SellAsync("Cash", (cashIn, 1000), (fee, 15));           // wallet -1000, drawer +1015
            await SellAsync("GCash", (cashOut, 500), (fee, 10));          // wallet +510, drawer -500
            await EnterAsync(GCashEntryKinds.Withdrawal, 200);
            await EnterAsync(GCashEntryKinds.TopUp, 50);

            var page = Today();
            Assert.Equal(5000 + 120 - 1000 + 510 - 200 + 50, page.Balance);
            Assert.Equal(120 + 1015 - 500, page.DrawerTotal);
            Assert.Equal((1000m, 1, 500m, 1, 25m), (page.CashIns, page.CashInCount, page.CashOuts, page.CashOutCount, page.Fees));

            // Money items aren't stock, and only the fee is a sale.
            Assert.Equal(0, cashIn.CurrentStock);
            Assert.Empty(_context.ZeroStockSaleAuditLogs);
            Assert.Equal(4 * 120 + 25, GCashLedger.SaleLines(_uow).ToList().Sum(l => l.SalePrice * l.Quantity));

            // The app shows 30 less: recorded, and tracking goes on from the real balance.
            await EnterAsync(GCashEntryKinds.Check, page.Balance!.Value - 30);
            var check = Today().Movements.First(m => m.Type == GCashEntryKinds.Check);
            Assert.Equal(-30, check.Difference);
            Assert.Equal(page.Balance - 30, Today().Balance);
        }

        [Fact]
        public async Task Drawer_HasItsOwnStartAndChecks()
        {
            var cashOut = await ProductAsync("out", 0, GCashItems.CashOut);
            var medicine = await ProductAsync("med", 100, stock: 50);
            var yesterday = DateTime.UtcNow.Date.AddDays(-1);

            // The wallet was checked before the drawer: the sale in between moves only the wallet.
            await EnterAsync(GCashEntryKinds.Check, 3000, yesterday.AddHours(1));
            var early = await SellAsync("Cash", (medicine, 100));
            early.InvoiceDate = yesterday.AddHours(2);
            await _context.SaveChangesAsync();
            await EnterAsync(GCashEntryKinds.Check, 800, yesterday.AddHours(3), account: GCashAccounts.Drawer);
            await EnterAsync(GCashEntryKinds.Withdrawal, 300, yesterday.AddHours(4), account: GCashAccounts.Drawer);
            Assert.Equal((3000m, 500m), (Today().OpeningBalance!.Value, Today().DrawerOpening!.Value));

            await SellAsync("Cash", (medicine, 100));
            await SellAsync("GCash", (cashOut, 200));
            Assert.Equal((3200m, 400m), (Today().Balance!.Value, Today().DrawerBalance!.Value));

            await EnterAsync(GCashEntryKinds.Check, 410, account: GCashAccounts.Drawer);
            var page = Today();
            Assert.Equal(10, page.Movements.Single(m => m.Type == GCashEntryKinds.Check).Difference);
            Assert.Equal((3200m, 410m), (page.Balance!.Value, page.DrawerBalance!.Value));
            Assert.Equal(1100, new GCashLedger(_uow).Day(_branch, yesterday, TimeSpan.Zero, GCashRules.Permissions).DrawerBalance + 600);
        }

        [Fact]
        public async Task OnlyRolesWithThePermission_SetTheBalance_OthersOnlyRecordACount()
        {
            static SaveGCashEntryRequest Reading(string kind, decimal amount) =>
                new() { SyncId = Guid.NewGuid(), Account = GCashAccounts.Drawer, Kind = kind, Amount = amount };
            var staff = Api(null, ModuleRegistry.Pages.GCASH, ModuleRegistry.Pages.GCASH_MANAGE);

            Assert.Equal(403, Assert.IsType<ObjectResult>(await staff.AddEntry(Reading(GCashEntryKinds.Check, 9000))).StatusCode);
            Assert.Null(Today().DrawerBalance);

            await EnterAsync(GCashEntryKinds.Check, 1000, account: GCashAccounts.Drawer);
            Assert.IsType<OkResult>(await staff.AddEntry(Reading(GCashEntryKinds.Count, 950)));
            var page = Today();
            Assert.Equal(1000, page.DrawerBalance);
            Assert.Equal(-50, page.Movements.Single(m => m.Type == GCashEntryKinds.Count).Difference);

            // Nor take the starting amount off, even their own.
            var start = _context.GCashEntries.Single(e => e.Kind == GCashEntryKinds.Check);
            Assert.IsType<ForbidResult>(await staff.RemoveEntry(start.Id));
            Assert.Equal(1000, Today().DrawerBalance);
        }

        [Fact]
        public void Migration_GivesAdministratorsEveryPermission_AndStaffTheDrawerOnes()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            using var context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(connection).Options, TestTenantContext.Instance);
            var migrator = context.GetService<IMigrator>();
            var all = context.Database.GetMigrations().ToList();
            var added = all.Single(m => m.EndsWith("_AddGCash"));
            migrator.Migrate(all[all.IndexOf(added) - 1]);
            context.Database.ExecuteSqlRaw("""
                INSERT INTO Tenants (Id, Name, IsActive, CreatedDate, VatRate, ShowVat) VALUES (91, 'A', 1, '2026-01-01', '12', 1), (92, 'B', 1, '2026-01-01', '12', 1);
                INSERT INTO AspNetRoles (Id, Name, NormalizedName, TenantId) VALUES
                    ('a1', 'Administrator', 'ADMINISTRATOR', 91), ('a2', 'Administrator', 'ADMINISTRATOR', 92), ('s1', 'Staff', 'STAFF', 91), ('u1', 'User', 'USER', 91);
                INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue) VALUES ('a1', 'access.pages', 'GCash');
                """);

            migrator.Migrate(added);

            var granted = context.Database.SqlQueryRaw<string>("SELECT RoleId || ':' || ClaimValue AS Value FROM AspNetRoleClaims").ToList();
            var admin = GCashRules.Permissions.Append(ModuleRegistry.Pages.GCASH).ToList();
            Assert.Equal(admin.Select(p => $"a1:{p}").Concat(admin.Select(p => $"a2:{p}"))
                .Append($"s1:{ModuleRegistry.Pages.GCASH}").Append($"s1:{ModuleRegistry.Pages.DRAWER_WITHDRAW}").Order(), granted.Order());
        }

        [Fact]
        public async Task OwnerTopUp_RaisesTheWallet_AndLowersTheDrawerOnlyWhenTheMoneyCameFromIt()
        {
            await EnterAsync(GCashEntryKinds.Check, 1000);
            await EnterAsync(GCashEntryKinds.Check, 3000, account: GCashAccounts.Drawer);
            await EnterAsync(GCashEntryKinds.TopUp, 500);
            Assert.Equal((1500m, 3000m), (Today().Balance!.Value, Today().DrawerBalance!.Value));

            await Api(null, GCashRules.Permissions).AddEntry(new SaveGCashEntryRequest { SyncId = Guid.NewGuid(), Kind = GCashEntryKinds.TopUp, Amount = 700, FromOther = true, Note = "Owner" });
            Assert.Equal((2200m, 2300m), (Today().Balance!.Value, Today().DrawerBalance!.Value));

            // Counting the drawer again settles its side only.
            await EnterAsync(GCashEntryKinds.Check, 2300, account: GCashAccounts.Drawer);
            var tomorrow = new GCashLedger(_uow).Day(_branch, DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero, GCashRules.Permissions);
            Assert.Equal((2200m, 2300m), (tomorrow.Balance!.Value, tomorrow.DrawerBalance!.Value));
        }

        [Fact]
        public async Task Staff_RecordMoneyTakenFromTheDrawer_ButNotGCashMoneyOrTopUps()
        {
            var staff = Api(null, ModuleRegistry.Pages.GCASH, ModuleRegistry.Pages.DRAWER_WITHDRAW);
            Task<IActionResult> Record(string account, string kind, string? note = "x") =>
                staff.AddEntry(new SaveGCashEntryRequest { SyncId = Guid.NewGuid(), Account = account, Kind = kind, Amount = 100, Note = note });
            await EnterAsync(GCashEntryKinds.Check, 1000);
            await EnterAsync(GCashEntryKinds.Check, 1000, account: GCashAccounts.Drawer);

            Assert.IsType<OkResult>(await Record(GCashAccounts.Drawer, GCashEntryKinds.BankDeposit, null));
            Assert.IsType<OkResult>(await Record(GCashAccounts.Drawer, GCashEntryKinds.Withdrawal));
            var month = new GCashLedger(_uow).Deposits(_branch, DateTime.UtcNow, TimeSpan.Zero);
            Assert.Equal(-100, Assert.Single(month).Drawer);
            Assert.Empty(new GCashLedger(_uow).Deposits(_branch, DateTime.UtcNow.AddMonths(-1), TimeSpan.Zero));
            Assert.IsType<BadRequestObjectResult>(await Record(GCashAccounts.Drawer, GCashEntryKinds.Withdrawal, " "));
            foreach (var (account, kind) in new[]
                     {
                         (GCashAccounts.Drawer, GCashEntryKinds.TopUp), (GCashAccounts.Wallet, GCashEntryKinds.TopUp), (GCashAccounts.Wallet, GCashEntryKinds.Withdrawal),
                         (GCashAccounts.Wallet, GCashEntryKinds.BankDeposit), (GCashAccounts.Wallet, GCashEntryKinds.TakenOut)
                     })
                Assert.Equal(403, Assert.IsType<ObjectResult>(await Record(account, kind)).StatusCode);
            Assert.Equal((1000m, 800m), (Today().Balance!.Value, Today().DrawerBalance!.Value));
        }

        [Fact]
        public async Task LateSaleAndNextDay_CorrectTheEarlierCheck()
        {
            var medicine = await ProductAsync("med", 100, stock: 50);
            var yesterday = DateTime.UtcNow.Date.AddDays(-1);
            await EnterAsync(GCashEntryKinds.Check, 1000, yesterday.AddHours(1));
            await EnterAsync(GCashEntryKinds.Check, 1100, yesterday.AddHours(20));
            GCashPageDto Yesterday() => new GCashLedger(_uow).Day(_branch, yesterday, TimeSpan.Zero, GCashRules.Permissions);
            Assert.Equal(100, Yesterday().Movements.First().Difference);

            // The sale that explains it arrives a day late, dated when it was made.
            var sale = await SellAsync("GCash", (medicine, 100));
            sale.InvoiceDate = yesterday.AddHours(12);
            await _context.SaveChangesAsync();
            Assert.Equal(0, Yesterday().Movements.First().Difference);
            Assert.Equal(1100, Yesterday().Balance);
            Assert.Equal(1100, Today().OpeningBalance);
        }

        [Fact]
        public async Task Refund_GivesTheMoneyBackTheWayItWasPaid_AndNeverRestocksMoney()
        {
            var cashIn = await ProductAsync("in", 0, GCashItems.CashIn);
            var fee = await ProductAsync("fee", 0, GCashItems.Fee);
            var medicine = await ProductAsync("med", 80, stock: 5);
            await _uow.Repository<RefundReason>().AddAsync(new RefundReason { Name = "Mistake", IsActive = true });
            await _uow.SaveChangesAsync();
            var reason = _context.RefundReasons.Single().Id;
            await EnterAsync(GCashEntryKinds.Check, 2000);
            var loaded = await SellAsync("Cash", (cashIn, 1000), (fee, 15));
            var sold = await SellAsync("GCash", (medicine, 80));
            Assert.Equal(1080, Today().Balance);

            foreach (var invoice in new[] { loaded, sold })
            {
                var lines = _context.InvoiceItems.Where(l => l.InvoiceId == invoice.Id).ToList();
                var controller = With(new InvoicesApiController(_uow, new AdjustmentService(_uow, _batches), _batches), As(Cashier));
                foreach (var line in lines)
                    Assert.IsType<OkObjectResult>(await controller.CreateRefund(new CreateRefundRequest
                        { InvoiceItemId = line.Id, Quantity = 1, RefundReasonId = reason, Restock = true, Notes = "" }));
            }

            var page = Today();
            Assert.Equal(2000, page.Balance);
            Assert.Equal(0, page.DrawerTotal);
            Assert.Equal(0, page.Fees);
            Assert.Equal(5, medicine.CurrentStock);
            Assert.Equal(0, cashIn.CurrentStock);
        }

        [Fact]
        public async Task SplitReceipt_CountsOnlyItsGCashPart_AndCancelledSalesNothing()
        {
            var cashOut = await ProductAsync("out", 0, GCashItems.CashOut);
            var fee = await ProductAsync("fee", 0, GCashItems.Fee);
            await EnterAsync(GCashEntryKinds.Check, 0);
            // As Loyverse sends it: 1,000 by GCash, the 15 fee in cash.
            var sale = await SellAsync("GCash", (cashOut, 1000), (fee, 15));
            sale.GCashAmount = 1000;
            await _context.SaveChangesAsync();
            Assert.Equal((1000m, -985m), (Today().Balance!.Value, Today().DrawerTotal));

            sale.StatusId = (int)StatusCollection.InvoiceStatus.Deleted;
            await _context.SaveChangesAsync();
            Assert.Equal((0m, 0m), (Today().Balance!.Value, Today().DrawerTotal));
        }

        [Fact]
        public async Task WrongFee_IsPointedOut()
        {
            var cashIn = await ProductAsync("in", 0, GCashItems.CashIn);
            var fee = await ProductAsync("fee", 0, GCashItems.Fee);
            // Saved twice: the table is replaced, not added to.
            foreach (var amount in new[] { 99m, 15m })
                Assert.IsType<NoContentResult>(await Api().SaveFees(new SaveGCashFeesRequest { Brackets = { new() { UpTo = 1000, Fee = amount } } }));
            Assert.Single(_context.GCashFeeBrackets);

            await SellAsync("Cash", (cashIn, 700), (fee, 15));
            await SellAsync("Cash", (cashIn, 700), (fee, 10));
            await SellAsync("Cash", (cashIn, 700));
            Assert.Equal(new decimal?[] { null, 15, 15 }, Today().Movements.OrderBy(m => m.InvoiceId).Select(m => m.ExpectedFee));
        }

        [Fact]
        public async Task Entry_ResentIsOnce_FutureIsNow_AndACancelledOneStaysListed()
        {
            var id = Guid.NewGuid();
            await EnterAsync(GCashEntryKinds.Check, 100, DateTime.UtcNow.AddDays(3), id);
            await EnterAsync(GCashEntryKinds.Check, 100, null, id);
            var entry = _context.GCashEntries.Single();
            Assert.True(entry.EntryDate <= DateTime.UtcNow);
            Assert.IsType<BadRequestObjectResult>(await EnterAsync(GCashEntryKinds.TopUp, 0));
            Assert.IsType<BadRequestObjectResult>(await EnterAsync("Other", 5));

            var manager = Guid.NewGuid();
            Assert.IsType<NoContentResult>(await Api(manager, GCashRules.Permissions).RemoveEntry(entry.Id));
            var listed = Today().Movements.Single();
            Assert.True(listed.Cancelled);
            Assert.Equal((manager, false), (_context.GCashEntries.Single().CancelledBy, _context.GCashEntries.Single().IsActive));
            Assert.Null(Today().Balance);
        }

        [Fact]
        public async Task Checkout_GCashItemWithoutAnAmount_IsRefused()
        {
            var cashIn = await ProductAsync("in", 0, GCashItems.CashIn);
            var result = await With(new SalesApiController(_uow, new SaleRecorder(_batches)), As(Cashier)).Checkout(new CheckoutRequest
                { SyncId = Guid.NewGuid(), Items = { new CartLineRequest { ProductId = cashIn.Id, Quantity = 1, UnitPrice = 0 } } });
            Assert.IsType<BadRequestObjectResult>(result);
            Assert.Empty(_context.Invoices);
        }
    }
}
