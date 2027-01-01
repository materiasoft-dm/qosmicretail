using System.Security.Claims;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Controllers.Api;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Notifications;
using Mercurius.Shared.Adjustments;
using Mercurius.Shared.Common;
using Mercurius.Shared.GCash;
using Mercurius.Shared.Products;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Tests.Products
{
    /// <summary>
    /// What someone with only part of the product permissions can change or see, and stock changes that wait for approval, through
    /// the real API controllers.
    /// </summary>
    public class ProductEditingTests : IDisposable
    {
        private static readonly Guid Ghen = Guid.NewGuid();
        private static readonly Guid Owner = Guid.NewGuid();
        private static readonly string[] Trusted = { P.PRODUCTS_INDEX, P.PRODUCTS_EDIT_DETAILS, P.PRODUCTS_EDIT_PRICE, P.PRODUCTS_INDEX_SHOW_COST, P.ADJUSTMENTS_REQUEST };

        private readonly SqliteConnection _connection;
        private readonly MercuriusDbContext _context;
        private readonly IUnitOfWork _uow;
        private readonly BatchPricingService _batches = new();
        // Not running: what is asked for is only noted.
        private readonly StockChangeAlerts _alerts = new(null!, null!, null!, new ConfigurationBuilder().Build(), NullLogger<StockChangeAlerts>.Instance);
        private readonly int _product;

        public ProductEditingTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _uow = new EfUnitOfWork(_context, TestTenantContext.Instance);

            var product = new Product
            {
                TenantId = TestTenantContext.DefaultTenantId, Name = "Biogesic", ProductCode = "10023", CurrentStock = 30, CurrentCostPrice = 4, CurrentSalePrice = 5,
                MarkUpPercentage = 25, IsActive = true
            };
            _context.Products.Add(product);
            _context.SaveChanges();
            _product = product.Id;
            // Two deliveries still at today's price, and a later one that came in dearer.
            AddBatch(10, 4, 5, daysAgo: 3);
            AddBatch(10, 4.2m, 5, daysAgo: 2);
            AddBatch(10, 5, 7, daysAgo: 1);
        }

        public void Dispose()
        {
            _uow.Dispose();
            _context.Dispose();
            _connection.Dispose();
        }

        private void AddBatch(decimal quantity, decimal cost, decimal price, int daysAgo)
        {
            _context.MedicineBatches.Add(new MedicineBatch
            {
                TenantId = TestTenantContext.DefaultTenantId, ProductId = _product, BatchNumber = $"B{daysAgo}", ReceivedDate = DateTime.UtcNow.AddDays(-daysAgo), ExpiryDate = MedicineBatch.NoExpiry,
                UnitCost = cost, UnitSalePrice = price, InitialQuantity = quantity, RemainingQuantity = quantity, IsActive = true
            });
            _context.SaveChanges();
        }

        private static ControllerContext As(Guid user, params string[] pages) => new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(pages.Select(p => new Claim(MercuriusClaimTypes.AccessPages, p))
                    .Append(new Claim(ClaimTypes.NameIdentifier, user.ToString())), "Test"))
            }
        };

        private ProductsApiController Products(params string[] pages) => new(_uow, null!, null!, null!, _batches) { ControllerContext = As(Ghen, pages) };
        private PurchaseOrdersApiController Orders(params string[] pages) => new(_uow) { ControllerContext = As(Ghen, pages) };
        private StockChangesApiController Stock(Guid user, params string[] pages) => new(_uow, new AdjustmentService(_uow, _batches), _alerts) { ControllerContext = As(user, pages) };

        private Product Saved => _context.Products.AsNoTracking().Single(p => p.Id == _product);
        private decimal[] BatchPrices => _context.MedicineBatches.AsNoTracking().OrderBy(b => b.ReceivedDate).Select(b => b.UnitSalePrice).ToArray();

        // ------------------------------------------------------------------ details and price

        [Fact]
        public async Task ANewPrice_ReachesTheBatchesAtTheOldPrice_SoTheNextSaleKeepsIt()
        {
            Assert.IsType<OkResult>(await Products(Trusted).UpdateDetails(_product, new UpdateProductDetailsRequest { SalePrice = 6 }));

            Assert.Equal(new[] { 6m, 6m, 7m }, BatchPrices);
            Assert.Equal((6m, 50m), (Saved.CurrentSalePrice!.Value, Saved.MarkUpPercentage)); // the markup follows, on a cost of 4
            await _batches.RefreshActivePriceAsync(_uow, _product);                           // what every sale ends with
            await _uow.SaveChangesAsync();
            Assert.Equal(6m, Saved.CurrentSalePrice);
        }

        [Fact]
        public async Task DetailsAndPrice_EachNeedTheirOwnPermission_AndTouchNothingElse()
        {
            var details = new ProductDetailsEdit { Name = " Biogesic Tablet ", Barcode = "480", Description = "For fever", Note = "Fast", LowStockCount = 20 };
            Assert.IsType<ForbidResult>(await Products(P.PRODUCTS_INDEX, P.PRODUCTS_EDIT_PRICE).UpdateDetails(_product, new() { Details = details }));
            Assert.IsType<ForbidResult>(await Products(P.PRODUCTS_INDEX, P.PRODUCTS_EDIT_DETAILS).UpdateDetails(_product, new() { SalePrice = 9 }));
            Assert.IsType<ForbidResult>(await Products(P.PRODUCTS_INDEX, P.PRODUCTS_EDIT_DETAILS).UpdateDetails(_product, new() { Details = details, SalePrice = 9 }));
            Assert.Equal(("Biogesic", 5m), (Saved.Name, Saved.CurrentSalePrice!.Value));

            Assert.IsType<OkResult>(await Products(P.PRODUCTS_EDIT_DETAILS).UpdateDetails(_product, new() { Details = details }));
            var saved = Saved;
            Assert.Equal(("Biogesic Tablet", "480", "For fever", "Fast", 20m), (saved.Name, saved.Barcode, saved.Description, saved.Note, saved.LowStockCount));
            Assert.Equal((4m, 5m, 25m, 30m, true, "10023"), (saved.CurrentCostPrice!.Value, saved.CurrentSalePrice!.Value, saved.MarkUpPercentage, saved.CurrentStock, saved.IsActive, saved.ProductCode));
            Assert.Equal((Ghen, 1), (saved.UpdatedBy!.Value, saved.DetailsVersion));
        }

        [Fact]
        public async Task AnEditFromAnOlderPage_IsRefused_WithoutTellingTheCost()
        {
            await Products(Trusted).UpdateDetails(_product, new() { SalePrice = 6, BaseDetailsVersion = 0 });

            var refused = Assert.IsType<ConflictObjectResult>(await Products(P.PRODUCTS_EDIT_PRICE).UpdateDetails(_product, new() { SalePrice = 8, BaseDetailsVersion = 0 }));
            var answer = System.Text.Json.JsonSerializer.SerializeToElement(refused.Value);
            Assert.Equal(6m, answer.GetProperty("currentSalePrice").GetDecimal());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, answer.GetProperty("currentCostPrice").ValueKind);
            Assert.DoesNotContain("cost", answer.GetProperty("error").GetString());
            Assert.Equal(6m, Saved.CurrentSalePrice);
        }

        [Fact]
        public async Task AFullEdit_ChangesThePriceOnlyWhenItWasTyped()
        {
            UpdateProductRequest Edit(decimal shown, decimal typed) => new()
            {
                ProductCode = "10023", Name = "Biogesic", CurrentCostPrice = 4, CurrentSalePrice = typed, BaseSalePrice = shown, IsActive = true
            };
            // The older stock ran out while the form was open, so the price moved to the next delivery's: saving something else keeps that.
            var product = await _uow.Repository<Product>().GetByIdAsync(_product);
            product!.CurrentSalePrice = 7;
            await _uow.SaveChangesAsync();
            Assert.IsType<OkResult>(await Products(P.PRODUCTS_EDIT).Update(_product, Edit(shown: 5, typed: 5)));
            Assert.Equal(7m, Saved.CurrentSalePrice);
            Assert.Equal(new[] { 5m, 5m, 7m }, BatchPrices);

            Assert.IsType<OkResult>(await Products(P.PRODUCTS_EDIT).Update(_product, Edit(shown: 7, typed: 8)));
            Assert.Equal(8m, Saved.CurrentSalePrice);
            Assert.Equal(new[] { 8m, 8m, 7m }, BatchPrices);
        }

        // ------------------------------------------------------------------ scanned barcodes

        [Fact]
        public async Task SaveBarcode_GivesAnItemItsFirstOne_AndSavingItAgainChangesNothing()
        {
            Assert.IsType<ForbidResult>(await Products(P.PRODUCTS_INDEX, P.PRODUCTS_EDIT_PRICE).SaveBarcode(_product, new() { Barcode = "4800153130012" }));
            foreach (var bad in new[] { " ", new string('4', ScannedCode.MaxLength + 1) })
                Assert.IsType<BadRequestObjectResult>(await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(_product, new() { Barcode = bad }));
            Assert.Null(Saved.Barcode);

            foreach (var same in new[] { " 0036000291452 ", "0036000291452", "036000291452" })
            {
                Assert.IsType<OkResult>(await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(_product, new() { Barcode = same }));
                Assert.Equal(("0036000291452", 1, Ghen), (Saved.Barcode, Saved.DetailsVersion, Saved.UpdatedBy!.Value));
            }
        }

        [Fact]
        public async Task SaveBarcode_ReplacesOne_OnlyForSomeoneWhoEditsProducts_AndOnlyTheOneTheySaw()
        {
            await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(_product, new() { Barcode = "480001" });

            Assert.IsType<ConflictObjectResult>(await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(_product, new() { Barcode = "480002" }));
            Assert.IsType<ForbidResult>(await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(_product, new() { Barcode = "480002", Replaces = "480001" }));
            Assert.IsType<ConflictObjectResult>(await Products(P.PRODUCTS_EDIT_DETAILS).SaveBarcode(_product, new() { Barcode = "480002", Replaces = "479999" }));
            Assert.Equal("480001", Saved.Barcode);

            Assert.IsType<OkResult>(await Products(P.PRODUCTS_EDIT_DETAILS).SaveBarcode(_product, new() { Barcode = "480002", Replaces = "480001" }));
            Assert.Equal("480002", Saved.Barcode);
        }

        [Fact]
        public async Task SaveBarcode_RefusesOneThatAnotherItemHas_UnlessThatOneIsSwitchedOff()
        {
            var other = new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Neozep", ProductCode = "480009", Barcode = "480001", CurrentSalePrice = 6, IsActive = true };
            _context.Products.Add(other);
            _context.SaveChanges();
            async Task<string> RefusedAsync(string barcode) => System.Text.Json.JsonSerializer.SerializeToElement(
                Assert.IsType<ConflictObjectResult>(await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(_product, new() { Barcode = barcode })).Value).GetProperty("error").GetString()!;
            Assert.Equal("480001 is already saved on \"Neozep\".", await RefusedAsync("480001"));
            Assert.Contains("Neozep", await RefusedAsync("480009")); // its SKU: scanning finds it by that too

            other.IsActive = false;
            _context.SaveChanges();
            Assert.IsType<OkResult>(await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(_product, new() { Barcode = "480001" }));
            Assert.IsType<NotFoundObjectResult>(await Products(P.PRODUCTS_SAVE_BARCODE).SaveBarcode(other.Id, new() { Barcode = "480003" }));
        }

        [Fact]
        public void AScannedCode_FindsTheWholeCodeOnly()
        {
            _context.Products.AddRange(
                new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Aspirin", ProductCode = "A1", Barcode = "14800153130012", IsActive = true },
                new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Neozep", ProductCode = "A2", Barcode = "4800153130012", IsActive = true },
                new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Tylenol", ProductCode = "A3", Barcode = "036000291452", IsActive = true },
                new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Old", ProductCode = "a2", Barcode = "4800777", IsActive = false });
            _context.SaveChanges();
            string Found(string code, bool activeOnly = true) => string.Join(",", Assert.IsType<ProductListResultDto>(
                Assert.IsType<OkObjectResult>(Products(P.PRODUCTS_INDEX).Get(code: code, activeOnly: activeOnly).Result).Value).Items.Select(i => i.Name));

            Assert.Equal("Neozep", Found("4800153130012"));
            Assert.Equal("Neozep", Found("a2"));
            Assert.Equal("Tylenol", Found("0036000291452"));
            Assert.Equal("Biogesic", Found("10023"));
            Assert.Equal("", Found("480015313001"));
            Assert.Equal("", Found("4800777"));
            Assert.Equal("Old", Found("4800777", activeOnly: false));
        }

        // ------------------------------------------------------------------ generic name

        [Fact]
        public void ASearch_FindsEveryBrandOfAGeneric_TheItemsThatSayItFirst()
        {
            _context.Products.Find(_product)!.GenericName = "Paracetamol 500mg";
            _context.Products.Add(new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Paracetamol 500mg (Rapidol)", ProductCode = "R1", GenericName = "Paracetamol 500mg", BrandName = "Rapidol", IsActive = true });
            _context.Products.Add(new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Aspilet 80mg", ProductCode = "A1", GenericName = "Aspirin 80mg", BrandName = "Aspilet", IsActive = true });
            _context.SaveChanges();
            string Found(string? sort) => string.Join(",", Assert.IsType<ProductListResultDto>(Assert.IsType<OkObjectResult>(Products(P.PRODUCTS_INDEX).Get(search: "paracetamol", sort: sort).Result).Value)
                .Items.Select(i => $"{i.ProductCode} {i.GenericNotInName}".Trim()));

            Assert.Equal("R1,10023 Paracetamol 500mg", Found(null));
            Assert.Equal("10023 Paracetamol 500mg,R1", Found("name"));
        }

        [Fact]
        public async Task AGenericNameInTheCategorysOwnField_IsOnTheItemToo()
        {
            var category = new ProductCategory { TenantId = TestTenantContext.DefaultTenantId, Name = "Antibiotics" };
            _context.Add(category);
            _context.SaveChanges();
            var field = new CategoryField { TenantId = TestTenantContext.DefaultTenantId, CategoryId = category.Id, FieldName = GenericNames.CategoryField };
            _context.Add(field);
            _context.SaveChanges();
            string? GenericName(int id) => _context.Products.AsNoTracking().Single(p => p.Id == id).GenericName;

            var item = Assert.IsType<CreatedProductDto>(Assert.IsType<OkObjectResult>(await Products(P.PRODUCTS_CREATE).Create(new CreateProductRequest
            {
                ProductCode = "20001", Name = "Zenith", ProductCategoryId = category.Id, CustomFieldValues = new() { [field.Id] = " Azithromycin 500mg " }
            })).Value);
            Assert.Equal("Azithromycin 500mg", GenericName(item.Id));

            foreach (var (typed, expected) in new[] { ("Azithromycin", "Azithromycin"), ("", "") })
            {
                Assert.IsType<OkResult>(await Products(P.PRODUCTS_EDIT).Update(item.Id, new UpdateProductRequest
                {
                    ProductCode = "20001", Name = "Zenith", ProductCategoryId = category.Id, IsActive = true, CustomFieldValues = new() { [field.Id] = typed }
                }));
                Assert.Equal(expected, GenericName(item.Id));
            }
            // Empty there, and always was: what the item's own name says stays.
            var known = Assert.IsType<CreatedProductDto>(Assert.IsType<OkObjectResult>(await Products(P.PRODUCTS_CREATE).Create(new CreateProductRequest
            {
                ProductCode = "20002", Name = "Himox 500mg", ProductCategoryId = category.Id, CustomFieldValues = new() { [field.Id] = "" }
            })).Value);
            Assert.Equal("Amoxicillin 500mg", GenericName(known.Id));
        }

        // ------------------------------------------------------------------ cost

        [Fact]
        public async Task OrdersBySomeoneWhoMayNotSeeCosts_StillHaveThem_AndNeverShowThem()
        {
            _context.Suppliers.Add(new Supplier { TenantId = TestTenantContext.DefaultTenantId, Name = "Zuellig", IsActive = true });
            var other = new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "Tape", ProductCode = "T", CurrentCostPrice = 37, IsActive = true };
            _context.Products.Add(other);
            _context.SaveChanges();
            var supplier = _context.Suppliers.Single().Id;
            CreatePurchaseOrderLineRequest Line(int product, decimal quantity, decimal? cost = null) => new() { ProductId = product, Quantity = quantity, EstimatedUnitCost = cost };
            decimal?[] Costs() => _context.PurchaseOrderItems.AsNoTracking().OrderBy(i => i.Id).Select(i => i.EstimatedUnitCost).ToArray();
            string[] staff = { P.PURCHASE_ORDERS_LIST, P.PURCHASE_ORDERS_CREATE, P.PURCHASE_ORDERS_EDIT };

            // A new order gets what the items cost now, as the form offers everyone else.
            await Orders(staff).Create(new() { SupplierId = supplier, Lines = { Line(_product, 10) } });
            Assert.Equal(new decimal?[] { 4 }, Costs());
            var order = _context.PurchaseOrders.Single().Id;

            // The owner puts in the real price; the next change by staff keeps it.
            await Orders([.. staff, P.PRODUCTS_INDEX_SHOW_COST]).Update(order, new() { SupplierId = supplier, Lines = { Line(_product, 10, 3.5m) } });
            await Orders(staff).Update(order, new() { SupplierId = supplier, Lines = { Line(other.Id, 1), Line(_product, 12) } });
            Assert.Equal(new decimal?[] { 37, 3.5m }, Costs());

            async Task<decimal?[]> Seen(params string[] pages) =>
                ((PurchaseOrderDetailDto)((OkObjectResult)(await Orders(pages).GetDetail(order)).Result!).Value!).Items.Select(i => i.EstimatedUnitCost).ToArray();
            Assert.Equal(new decimal?[] { null, null }, await Seen(staff));
            Assert.Equal(new decimal?[] { 37, 3.5m }, await Seen([.. staff, P.PRODUCTS_INDEX_SHOW_COST]));
        }

        // ------------------------------------------------------------------ stock changes

        private static CreateStockChangeRequest TakeOff(int product, decimal units, string? note = null) =>
            new() { ProductId = product, StockSeen = 30, Difference = -units, ReasonId = 0, Note = note, RequestedAt = DateTime.UtcNow };

        private StockChange Change => _context.StockChanges.AsNoTracking().OrderByDescending(c => c.Id).First();

        [Fact]
        public async Task AStaffStockChange_MovesNothingUntilApproved_ThenOnce_InTheirName()
        {
            Assert.IsType<OkObjectResult>(await Stock(Ghen, Trusted).Create(TakeOff(_product, 12, "Crushed")));
            Assert.Equal((30m, StockChangeStatus.Waiting), (Saved.CurrentStock, Change.Status));
            Assert.Empty(_context.Adjustments);

            // Three are sold while it waits: the difference is what was asked for, not a number for the shelf.
            var product = await _uow.Repository<Product>().GetByIdAsync(_product);
            product!.CurrentStock -= 3;
            await _uow.SaveChangesAsync();

            var owner = Stock(Owner, P.ADJUSTMENTS_APPROVE);
            Assert.IsType<NoContentResult>(await owner.Approve(Change.Id));
            Assert.Equal(15m, Saved.CurrentStock);
            var adjustment = _context.Adjustments.Include(a => a.Reason).AsNoTracking().Single();
            Assert.Equal((12m, Ghen, "Crushed", StockChangesApiController.CorrectionDownReason), (adjustment.Quantity, adjustment.CreatedBy, adjustment.Note, adjustment.Reason!.Name));
            Assert.Equal((StockChangeStatus.Approved, Owner, adjustment.Id), (Change.Status, Change.DecidedBy!.Value, Change.AdjustmentId!.Value));
            Assert.Equal(18m, _context.MedicineBatches.AsNoTracking().Select(b => b.RemainingQuantity).ToList().Sum()); // the oldest 10 and 2 of the next

            Assert.IsType<ConflictObjectResult>(await owner.Approve(Change.Id));
            Assert.IsType<ConflictObjectResult>(await owner.Decline(Change.Id, new()));
            Assert.Equal(15m, Saved.CurrentStock);
        }

        [Fact]
        public async Task DecliningOrTakingBack_LeavesTheStock_AndOnlyWhoeverAskedCanTakeItBack()
        {
            var staff = Stock(Ghen, Trusted);
            await staff.Create(TakeOff(_product, 5));
            Assert.IsType<NotFoundObjectResult>(await Stock(Guid.NewGuid(), Trusted).Withdraw(Change.Id));
            Assert.IsType<NoContentResult>(await staff.Withdraw(Change.Id));
            Assert.Equal(StockChangeStatus.Withdrawn, Change.Status);
            Assert.IsType<ConflictObjectResult>(await Stock(Owner, P.ADJUSTMENTS_APPROVE).Approve(Change.Id));

            await staff.Create(TakeOff(_product, 5));
            Assert.IsType<NoContentResult>(await Stock(Owner, P.ADJUSTMENTS_APPROVE).Decline(Change.Id, new() { Note = "Count again" }));
            Assert.Equal((StockChangeStatus.Declined, "Count again"), (Change.Status, Change.DecisionNote));
            Assert.Equal(30m, Saved.CurrentStock);
            Assert.Empty(_context.Adjustments);
        }

        [Fact]
        public async Task SomeoneWhoMayChangeStock_ChangesItAtOnce_AndSomeoneWithoutAPermissionNotAtAll()
        {
            Assert.IsType<ForbidResult>(await Stock(Ghen, P.PRODUCTS_INDEX, P.PRODUCTS_EDIT).Create(TakeOff(_product, 1)));
            Assert.IsType<ForbidResult>((await Stock(Ghen, P.PRODUCTS_INDEX).GetForProduct(_product)).Result);

            foreach (var permission in new[] { P.ADJUSTMENTS_CREATE, P.ADJUSTMENTS_APPROVE })
                Assert.IsType<OkObjectResult>(await Stock(Owner, permission).Create(TakeOff(_product, 1)));
            Assert.Equal(28m, Saved.CurrentStock);
            Assert.Empty(_context.StockChanges);
            Assert.Equal(2, _context.Adjustments.Count());
        }

        [Fact]
        public async Task AStockChange_IsChecked()
        {
            var staff = Stock(Ghen, Trusted);
            var found = new AdjustmentReason { TenantId = TestTenantContext.DefaultTenantId, Name = "Found in storage", IsInbound = true, IsActive = true };
            var off = new AdjustmentReason { TenantId = TestTenantContext.DefaultTenantId, Name = "Old reason", IsInbound = false, IsActive = false };
            var cashIn = new Product { TenantId = TestTenantContext.DefaultTenantId, Name = "GCash cash-in", ProductCode = "G", GCashKind = GCashItems.CashIn, IsActive = true };
            _context.AddRange(found, off, cashIn);
            _context.SaveChanges();

            async Task RefusedAsync(CreateStockChangeRequest request) => Assert.IsType<BadRequestObjectResult>(await staff.Create(request));
            await RefusedAsync(TakeOff(_product, 0));
            await RefusedAsync(TakeOff(987654, 1));
            await RefusedAsync(TakeOff(cashIn.Id, 1));
            await RefusedAsync(new() { ProductId = _product, Difference = -1, ReasonId = found.Id }); // a reason for adding
            await RefusedAsync(new() { ProductId = _product, Difference = -1, ReasonId = off.Id });
            await RefusedAsync(TakeOff(_product, 1, new string('x', StockChangeRules.MaxNoteLength + 1)));
            Assert.Empty(_context.StockChanges);

            // The app's own reasons and switched-off ones aren't offered; a plain correction each way always is.
            var offered = ((ProductStockDto)((OkObjectResult)(await staff.GetForProduct(_product)).Result!).Value!).Reasons;
            Assert.Equal(new[] { "Found in storage", "Stock correction", "Stock correction (decrease)" }, offered.Select(r => r.Name).Order());
        }

        [Fact]
        public async Task TheList_ShowsApproversEverything_AndOthersTheirOwn()
        {
            await Stock(Ghen, Trusted).Create(TakeOff(_product, 1));
            await Stock(Guid.NewGuid(), Trusted).Create(TakeOff(_product, 2));
            decimal[] Listed(StockChangesApiController api) => ((ListResultDto<StockChangeDto>)((OkObjectResult)api.Get().Result!).Value!).Items.Select(i => i.Difference).ToArray();
            Assert.Equal(new[] { -1m, -2m }, Listed(Stock(Owner, P.ADJUSTMENTS_APPROVE)));
            Assert.Equal(new[] { -1m }, Listed(Stock(Ghen, Trusted)));
            Assert.IsType<ForbidResult>(Stock(Ghen, P.ADJUSTMENTS_CREATE).Get().Result);
        }
    }
}
