using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Controllers.Api;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Invoices;
using Mercurius.Shared.Sales;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Mercurius.Tests.Sales
{
    /// <summary>
    /// Web checkout and refunds driven through the real controllers against an in-memory SQLite
    /// database: pricing, stock and batch bookkeeping, and what gets saved.
    /// </summary>
    public class SellingTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly MercuriusDbContext _context;
        private readonly IUnitOfWork _unitOfWork;
        private readonly BatchPricingService _batchPricing = new();
        private static readonly Guid CashierId = Guid.NewGuid();

        public SellingTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            var options = new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options;
            _context = new MercuriusDbContext(options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _unitOfWork = new EfUnitOfWork(_context, TestTenantContext.Instance);

            foreach (var status in Enum.GetValues<StatusCollection.InvoiceStatus>())
            {
                _context.InvoiceStatuses.Add(new InvoiceStatus { Id = (int)status, Name = status.ToString(), CssClass = "" });
            }
            _context.SaveChanges();
        }

        public void Dispose()
        {
            _unitOfWork.Dispose();
            _context.Dispose();
            _connection.Dispose();
        }

        private SalesApiController SalesController() => WithUser(new SalesApiController(_unitOfWork, new SaleRecorder(_batchPricing)));

        private InvoicesApiController InvoicesController() =>
            WithUser(new InvoicesApiController(_unitOfWork, new AdjustmentService(_unitOfWork, _batchPricing), _batchPricing));

        private static T WithUser<T>(T controller) where T : ControllerBase
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, CashierId.ToString()),
                new Claim(ClaimTypes.Name, "cashier@test")
            }, "Test");
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };
            return controller;
        }

        private async Task<Product> AddProductAsync(decimal stock, decimal price = 10m, decimal cost = 6m)
        {
            var product = new Product
            {
                Name = "Paracetamol 500mg",
                ProductCode = "PARA-" + Guid.NewGuid().ToString("N")[..6],
                CurrentStock = stock,
                CurrentSalePrice = price,
                CurrentCostPrice = cost,
                IsActive = true
            };
            await _unitOfWork.Repository<Product>().AddAsync(product);
            await _unitOfWork.SaveChangesAsync();
            return product;
        }

        private async Task<MedicineBatch> AddBatchAsync(Product product, decimal remaining, decimal salePrice, decimal cost, int daysAgo)
        {
            var batch = new MedicineBatch
            {
                ProductId = product.Id,
                BatchNumber = "B" + daysAgo,
                ExpiryDate = DateTime.UtcNow.AddYears(1),
                ReceivedDate = DateTime.UtcNow.AddDays(-daysAgo),
                UnitCost = cost,
                UnitSalePrice = salePrice,
                InitialQuantity = remaining,
                RemainingQuantity = remaining,
                IsActive = true
            };
            await _unitOfWork.Repository<MedicineBatch>().AddAsync(batch);
            await _unitOfWork.SaveChangesAsync();
            return batch;
        }

        private static CheckoutRequest Ticket(Product product, int quantity, decimal? shownPrice, string method = "Cash", decimal received = 1000m) => new()
        {
            SyncId = Guid.NewGuid(),
            PaymentMethod = method,
            AmountReceived = received,
            Items = new List<CartLineRequest> { new() { ProductId = product.Id, Quantity = quantity, UnitPrice = shownPrice } }
        };

        [Fact]
        public async Task Checkout_TicketPriceOutOfDate_ReturnsCurrentPricesAndSavesNothing()
        {
            var product = await AddProductAsync(stock: 7, price: 10m);
            await AddBatchAsync(product, remaining: 3, salePrice: 10m, cost: 6m, daysAgo: 10);
            await AddBatchAsync(product, remaining: 4, salePrice: 12m, cost: 7m, daysAgo: 1);

            // The ticket shows the oldest batch's ₱10, but only the newer ₱12 batch can cover 4.
            var result = await SalesController().Checkout(Ticket(product, 4, shownPrice: 10m));

            var conflict = Assert.IsType<ConflictObjectResult>(result);
            var body = Assert.IsType<CheckoutPriceChangeDto>(conflict.Value);
            Assert.Equal(12m, Assert.Single(body.Prices).UnitPrice);
            Assert.Empty(_context.Invoices);
            Assert.Equal(7m, _context.Products.Single().CurrentStock);
        }

        [Fact]
        public async Task Checkout_TicketPriceCurrent_ChargesItAndRecordsPaymentMethod()
        {
            var product = await AddProductAsync(stock: 10, price: 10m, cost: 6m);

            var request = Ticket(product, 2, shownPrice: 10m, method: "card");
            var result = Assert.IsType<OkObjectResult>(await SalesController().Checkout(request));

            var sale = Assert.IsType<CheckoutResultDto>(result.Value);
            Assert.Equal(20m, sale.Total);
            var invoice = _context.Invoices.Single();
            Assert.Equal(PaymentMethods.Card, invoice.PaymentMethod);
            Assert.EndsWith("-" + request.SyncId!.Value.ToString("N")[..4].ToUpperInvariant(), invoice.InvoiceNumber);
            var line = _context.InvoiceItems.Single();
            Assert.Equal(10m, line.SalePrice);
            Assert.Equal(6m, line.CostPrice);
            Assert.Equal(8m, _context.Products.Single().CurrentStock);
        }

        [Fact]
        public async Task Checkout_FromOlderTillWithoutTicketPrice_ChargesServerPrice()
        {
            var product = await AddProductAsync(stock: 10, price: 10m);

            var result = Assert.IsType<OkObjectResult>(await SalesController().Checkout(Ticket(product, 1, shownPrice: null)));

            Assert.Equal(10m, Assert.IsType<CheckoutResultDto>(result.Value).Total);
        }

        [Fact]
        public async Task OfflineSale_KeepsThePriceTheCustomerPaid()
        {
            var product = await AddProductAsync(stock: 10, price: 15m);
            var ticket = Ticket(product, 2, shownPrice: 12m);
            var offline = new OfflineSaleRequest
            {
                SyncId = ticket.SyncId,
                CreatedAtUtc = DateTime.UtcNow.AddHours(-3),
                PaymentMethod = ticket.PaymentMethod,
                AmountReceived = ticket.AmountReceived,
                Items = ticket.Items
            };

            Assert.IsType<OkObjectResult>(await SalesController().SyncOfflineSale(offline));

            Assert.Equal(12m, _context.InvoiceItems.Single().SalePrice);
        }

        [Fact]
        public async Task Checkout_ProductNoLongerInCatalog_FailsInsteadOfDroppingTheLine()
        {
            var product = await AddProductAsync(stock: 10);
            var request = Ticket(product, 1, shownPrice: 10m);
            request.Items.Add(new CartLineRequest { ProductId = 9999, Quantity = 1, UnitPrice = 5m });

            Assert.IsType<BadRequestObjectResult>(await SalesController().Checkout(request));
            Assert.Empty(_context.Invoices);
        }

        [Fact]
        public async Task Checkout_NoSingleBatchCoversLine_TakesShortfallFromOtherBatchesWithoutGoingNegative()
        {
            var product = await AddProductAsync(stock: 7, price: 10m);
            var older = await AddBatchAsync(product, remaining: 4, salePrice: 10m, cost: 6m, daysAgo: 10);
            var newer = await AddBatchAsync(product, remaining: 3, salePrice: 12m, cost: 7m, daysAgo: 1);

            // 5 units: neither batch covers it alone, so it's priced from the newest (as before).
            Assert.IsType<OkObjectResult>(await SalesController().Checkout(Ticket(product, 5, shownPrice: 12m)));

            Assert.Equal(0m, _context.MedicineBatches.Single(b => b.Id == newer.Id).RemainingQuantity);
            Assert.Equal(2m, _context.MedicineBatches.Single(b => b.Id == older.Id).RemainingQuantity);
            Assert.Equal(2m, _context.Products.Single().CurrentStock);
        }

        [Fact]
        public async Task Checkout_Oversell_LeavesBatchesAtZeroAndLogsStockBeforeTheSale()
        {
            var product = await AddProductAsync(stock: 2, price: 10m);
            var batch = await AddBatchAsync(product, remaining: 2, salePrice: 10m, cost: 6m, daysAgo: 1);

            Assert.IsType<OkObjectResult>(await SalesController().Checkout(Ticket(product, 3, shownPrice: 10m)));

            Assert.Equal(0m, _context.MedicineBatches.Single(b => b.Id == batch.Id).RemainingQuantity);
            Assert.Equal(-1m, _context.Products.Single().CurrentStock);
            Assert.Equal(2m, _context.ZeroStockSaleAuditLogs.Single().StockAtTimeOfSale);
        }

        [Fact]
        public async Task Refund_WithRestock_PutsUnitsBackOnTheBatchTheyCameFrom()
        {
            var product = await AddProductAsync(stock: 5, price: 10m);
            var batch = await AddBatchAsync(product, remaining: 5, salePrice: 10m, cost: 6m, daysAgo: 1);
            Assert.IsType<OkObjectResult>(await SalesController().Checkout(Ticket(product, 3, shownPrice: 10m)));
            var reason = new RefundReason { Name = "Damaged", IsActive = true };
            await _unitOfWork.Repository<RefundReason>().AddAsync(reason);
            await _unitOfWork.SaveChangesAsync();

            var result = await InvoicesController().CreateRefund(new CreateRefundRequest
            {
                InvoiceItemId = _context.InvoiceItems.Single().Id,
                Quantity = 2,
                RefundReasonId = reason.Id,
                Restock = true
            });

            Assert.IsType<OkObjectResult>(result);
            Assert.Equal(4m, _context.Products.Single().CurrentStock);
            Assert.Equal(4m, _context.MedicineBatches.Single(b => b.Id == batch.Id).RemainingQuantity);
        }

        private async Task<Discount> AddDiscountAsync(string name, bool isPercentage, decimal value, bool isActive = true)
        {
            var discount = new Discount { Name = name, IsPercentage = isPercentage, Value = value, IsActive = isActive };
            await _unitOfWork.Repository<Discount>().AddAsync(discount);
            await _unitOfWork.SaveChangesAsync();
            return discount;
        }

        private static SaleDiscountRequest On(Discount d, params Product[] products) => new()
        {
            DiscountId = d.Id, Name = d.Name, IsPercentage = d.IsPercentage, Value = d.Value, ProductIds = products.Select(p => p.Id).ToList()
        };

        private static CheckoutRequest Ticket(IEnumerable<(Product Product, int Quantity)> lines, params SaleDiscountRequest[] discounts) => new()
        {
            SyncId = Guid.NewGuid(),
            PaymentMethod = "Cash",
            AmountReceived = 1000m,
            Items = lines.Select(l => new CartLineRequest { ProductId = l.Product.Id, Quantity = l.Quantity, UnitPrice = l.Product.CurrentSalePrice }).ToList(),
            Discounts = discounts.ToList()
        };

        [Fact]
        public async Task Checkout_Discounts_ComeOffTheirItemsAndAreKeptOnTheSale()
        {
            var a = await AddProductAsync(stock: 10, price: 10m);
            var b = await AddProductAsync(stock: 10, price: 33.33m);
            var c = await AddProductAsync(stock: 10, price: 7m);
            var senior = await AddDiscountAsync("Senior", true, 20m);
            var promo = await AddDiscountAsync("Promo", false, 5m);
            var request = Ticket(new[] { (a, 2), (b, 1), (c, 1) }, On(senior, b), On(promo, a, c));

            var sale = Assert.IsType<CheckoutResultDto>(Assert.IsType<OkObjectResult>(await SalesController().Checkout(request)).Value);

            var items = _context.InvoiceItems.ToList();
            Assert.Equal(26.66m, items.Single(i => i.ProductId == b.Id).CustomTotalPrice);       // 33.33 - 6.67
            Assert.Equal("Senior (20%)", items.Single(i => i.ProductId == b.Id).DiscountName);
            Assert.Equal(16.30m, items.Single(i => i.ProductId == a.Id).CustomTotalPrice);       // 5 shared 20 : 7
            Assert.Equal(5.70m, items.Single(i => i.ProductId == c.Id).CustomTotalPrice);
            Assert.Equal("Promo (₱5.00)", items.Single(i => i.ProductId == c.Id).DiscountName);
            Assert.Equal(48.66m, sale.Total);
            Assert.Equal(951.34m, sale.Change);

            // Sent again after a lost answer: the same sale, with the discounted total.
            var again = Assert.IsType<CheckoutResultDto>(Assert.IsType<OkObjectResult>(await SalesController().Checkout(request)).Value);
            Assert.Equal(sale.InvoiceId, again.InvoiceId);
            Assert.Equal(48.66m, again.Total);
        }

        [Fact]
        public async Task Checkout_DiscountChangedOrSwitchedOff_IsTurnedBackWithTheCurrentOnes()
        {
            var product = await AddProductAsync(stock: 10, price: 10m);
            var off = await AddDiscountAsync("Old promo", true, 5m, isActive: false);
            var senior = await AddDiscountAsync("Senior", true, 20m);
            var outdated = On(senior, product);
            outdated.Value = 50m;

            foreach (var discount in new[] { On(off, product), outdated })
            {
                var body = Assert.IsType<CheckoutPriceChangeDto>(Assert.IsType<ConflictObjectResult>(
                    await SalesController().Checkout(Ticket(new[] { (product, 1) }, discount))).Value);
                Assert.Equal(20m, Assert.Single(body.Discounts!).Value);
            }
            Assert.Empty(_context.Invoices);
        }

        [Fact]
        public async Task OfflineSale_KeepsTheDiscountTheCustomerGot_EvenIfItChangedSince()
        {
            var product = await AddProductAsync(stock: 10, price: 10m);
            var promo = await AddDiscountAsync("Promo", true, 10m, isActive: false);
            var ticket = Ticket(new[] { (product, 3) }, On(promo, product));

            Assert.IsType<OkObjectResult>(await SalesController().SyncOfflineSale(new OfflineSaleRequest
            {
                SyncId = ticket.SyncId, Items = ticket.Items, Discounts = ticket.Discounts, AmountReceived = 27m, CreatedAtUtc = DateTime.UtcNow.AddHours(-1)
            }));

            Assert.Equal(27m, _context.InvoiceItems.Single().CustomTotalPrice);
            Assert.Equal("Promo (10%)", _context.InvoiceItems.Single().DiscountName);
        }

        [Fact]
        public async Task Checkout_TwoDiscountsOnOneItem_IsRefused()
        {
            var product = await AddProductAsync(stock: 10, price: 10m);
            var senior = await AddDiscountAsync("Senior", true, 20m);
            var promo = await AddDiscountAsync("Promo", false, 5m);

            Assert.IsType<BadRequestObjectResult>(await SalesController().Checkout(
                Ticket(new[] { (product, 1) }, On(senior, product), On(promo, product))));
            Assert.Empty(_context.Invoices);
        }

        [Fact]
        public async Task FullyDiscountedLine_CountsAsZero_InTheSalesReports()
        {
            var product = await AddProductAsync(stock: 10, price: 10m);
            var free = await AddDiscountAsync("Staff", true, 100m);
            Assert.IsType<OkObjectResult>(await SalesController().Checkout(Ticket(new[] { (product, 2) }, On(free, product))));

            var report = await new SalesReports(_unitOfWork).ItemSalesAsync(product.Id, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), false, default);

            var line = Assert.Single(report!.Lines);
            Assert.Equal(0m, line.Total);
            Assert.Equal(20m, line.Discount);
        }

        [Theory]
        [InlineData(112, 12, 12)]
        [InlineData(23, 12, 2.46)]   // 2.4642...
        [InlineData(0, 12, 0)]
        [InlineData(112, 0, 0)]      // VAT not shown
        public void Vat_IsWorkedOutFromTheVatInclusiveAmount(double amount, double rate, double expected)
        {
            Assert.Equal((decimal)expected, Mercurius.Shared.Reports.Vat.Included((decimal)amount, (decimal)rate));
        }

        [Theory]
        [InlineData(5, new[] { 10.0, 10.0, 10.0 }, new[] { 1.67, 1.66, 1.67 })]
        [InlineData(50, new[] { 20.0, 7.5 }, new[] { 20.0, 7.5 })]      // never below zero
        [InlineData(0.01, new[] { 1.0, 1.0 }, new[] { 0.01, 0.0 })]
        public void FixedAmount_IsTakenOnce_AndSharesAddUp(double amount, double[] totals, double[] expected)
        {
            var split = SaleDiscounts.Split(false, (decimal)amount, totals.Select(t => (decimal)t).ToList());
            Assert.Equal(expected.Select(e => (decimal)e), split);
        }

        [Theory]
        [InlineData("Card", null, "Card")]
        [InlineData(" cash ", null, "Cash")]
        [InlineData(null, "Paid by card", "Card")]
        [InlineData(null, "Senior (Paid by cash)", "Cash")]
        [InlineData(null, null, "Cash")]
        public void PaymentMethod_FromTillOrOlderNotes(string? method, string? notes, string expected)
        {
            Assert.Equal(expected, PaymentMethods.Normalize(method, notes));
        }
    }
}
