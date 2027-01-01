using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Controllers.Api;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Shipments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Mercurius.Tests.Sales
{
    /// <summary>
    /// Recording a shipment as Received is what puts stock on the shelf: stock, a batch at the
    /// delivery's prices, the shipment's lines, and the purchase order moving on.
    /// </summary>
    public class ReceivingTests : IDisposable
    {
        private const int Pending = 1, Received = 2, Damaged = 4;
        private static readonly Guid Ghen = Guid.NewGuid();

        private readonly SqliteConnection _connection;
        private readonly MercuriusDbContext _context;
        private readonly IUnitOfWork _unitOfWork;

        public ReceivingTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _unitOfWork = new EfUnitOfWork(_context, TestTenantContext.Instance);

            _context.ShipmentArrivalStatuses.AddRange(
                new ShipmentArrivalStatus { Id = Pending, Name = "Pending", IsActive = true, CssClass = "" },
                new ShipmentArrivalStatus { Id = Received, Name = "Received", IsActive = true, CssClass = "" },
                new ShipmentArrivalStatus { Id = 3, Name = "Delayed", IsActive = true, CssClass = "" },
                new ShipmentArrivalStatus { Id = Damaged, Name = "Damaged", IsActive = true, CssClass = "" });
            _context.SaveChanges();
        }

        public void Dispose()
        {
            _unitOfWork.Dispose();
            _context.Dispose();
            _connection.Dispose();
        }

        private ShipmentsApiController Controller(params string[] permissions)
        {
            var controller = new ShipmentsApiController(_unitOfWork, new StockReceiving(new BatchPricingService()),
                receiptOcr: null!, claudeReader: null!, chatReader: null!, readerSettings: null!, // receipt scanning isn't tested here
                receiptNames: new ReceiptNameMemory(_unitOfWork), authorization: null!,
                logger: Microsoft.Extensions.Logging.Abstractions.NullLogger<ShipmentsApiController>.Instance);
            var identity = new ClaimsIdentity(permissions.Select(p => new Claim(MercuriusClaimTypes.AccessPages, p)).Concat(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, Ghen.ToString()),
                new Claim(MercuriusClaimTypes.TenantId, TestTenantContext.DefaultTenantId.ToString())
            }), "Test");
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };
            return controller;
        }

        private async Task<Product> AddProductAsync(decimal stock, decimal price = 10m, decimal cost = 6m, string? name = null)
        {
            var product = new Product
            {
                Name = name ?? "Paracetamol 500mg", ProductCode = "P-" + Guid.NewGuid().ToString("N")[..6],
                CurrentStock = stock, CurrentSalePrice = price, CurrentCostPrice = cost, IsActive = true
            };
            await _unitOfWork.Repository<Product>().AddAsync(product);
            await _unitOfWork.SaveChangesAsync();
            return product;
        }

        private static ShipmentItemRequest Line(Product product, decimal quantity, decimal cost = 7m, decimal price = 12m, string? batch = null, DateTime? expiry = null) => new()
        {
            ProductId = product.Id, Quantity = quantity, UnitCost = cost, UnitSalePrice = price, BatchNumber = batch, ExpiryDate = expiry
        };

        private static CreateShipmentRequest Shipment(int statusId, params ShipmentItemRequest[] items) => new()
        {
            SyncId = Guid.NewGuid(), StatusId = statusId, Items = items.ToList()
        };

        private async Task<int> RecordAsync(CreateShipmentRequest request)
        {
            var saved = Assert.IsType<OkObjectResult>(await Controller().Create(request)).Value!;
            _context.ChangeTracker.Clear();
            return (int)saved.GetType().GetProperty("id")!.GetValue(saved)!;
        }

        private async Task<ShipmentDetailDto> OpenAsync(int id, params string[] permissions) =>
            (ShipmentDetailDto)Assert.IsType<OkObjectResult>((await Controller(permissions).GetDetail(id)).Result).Value!;

        private static string Error(IActionResult result) =>
            (string)Assert.IsType<BadRequestObjectResult>(result).Value!.GetType().GetProperty("error")!.GetValue(((BadRequestObjectResult)result).Value)!;

        private async Task<PurchaseOrder> AddPurchaseOrderAsync(string status, params (Product Product, decimal Quantity)[] lines)
        {
            var supplier = new Supplier { Name = "Norvic Drugs", IsActive = true };
            await _unitOfWork.Repository<Supplier>().AddAsync(supplier);
            await _unitOfWork.SaveChangesAsync();
            var order = new PurchaseOrder { OrderNumber = "PO-" + Guid.NewGuid().ToString("N")[..6], SupplierId = supplier.Id, Status = status };
            await _unitOfWork.Repository<PurchaseOrder>().AddAsync(order);
            await _unitOfWork.SaveChangesAsync();
            foreach (var (product, quantity) in lines)
            {
                await _unitOfWork.Repository<PurchaseOrderItem>().AddAsync(
                    new PurchaseOrderItem { PurchaseOrderId = order.Id, ProductId = product.Id, Quantity = quantity, EstimatedUnitCost = 7m });
            }
            await _unitOfWork.SaveChangesAsync();
            return order;
        }

        [Fact]
        public async Task ReceivedShipmentFromAReceipt_TeachesTheSuppliersWording_AndACorrectionMovesIt()
        {
            var product = await AddProductAsync(stock: 0, name: "Cetirizine Hydrochloride 10mg Tablet");
            var other = await AddProductAsync(stock: 0, name: "Cetirizine 10mg Syrup");
            var supplier = new Supplier { Name = "Zuellig", IsActive = true };
            await _unitOfWork.Repository<Supplier>().AddAsync(supplier);
            await _unitOfWork.SaveChangesAsync();

            var first = Shipment(Received, Line(other, 10));
            first.SupplierId = supplier.Id;
            first.ReceiptMatches = new() { new ReceiptMatchRequest { ReceiptText = "  Cetirizine  HCl 10mg tab ", ProductId = other.Id },
                                           new ReceiptMatchRequest { ReceiptText = "Not on the shipment", ProductId = product.Id } };
            Assert.IsType<OkObjectResult>(await Controller().Create(first));

            var second = Shipment(Received, Line(product, 10));
            second.SupplierId = supplier.Id;
            second.ReceiptMatches = new() { new ReceiptMatchRequest { ReceiptText = "CETIRIZINE HCL 10MG TAB", ProductId = product.Id } };
            Assert.IsType<OkObjectResult>(await Controller().Create(second));

            _context.ChangeTracker.Clear();
            var name = Assert.Single(_context.ReceiptNames.ToList()); // only lines that were saved on the shipment are learned
            Assert.Equal(supplier.Id, name.SupplierId);
            Assert.Equal(product.Id, name.ProductId);               // staff corrected it on the second delivery
            Assert.Equal("CETIRIZINE HCL 10MG TAB", name.ReceiptText);
            Assert.Equal("cetirizine hydrochloride 10mg tablet", name.NormalizedText);
            Assert.Equal(1, name.TimesConfirmed);

            var memory = new ReceiptNameMemory(_unitOfWork);
            Assert.Equal(product.Id, ReceiptNameMemory.Lookup(memory.Load(supplier.Id), supplier.Id)["cetirizine hydrochloride 10mg tablet"]);
        }

        [Fact]
        public async Task ReceivedShipment_AddsStock_StartsABatchAtTheDeliveryPrices_AndKeepsTheLine()
        {
            var product = await AddProductAsync(stock: 5, price: 10m, cost: 6m);

            var request = Shipment(Received, Line(product, quantity: 20, cost: 7m, price: 12m));
            request.Items[0].BatchNumber = "LOT-42";
            request.Items[0].ExpiryDate = new DateTime(2028, 3, 31, 0, 0, 0, DateTimeKind.Utc);
            Assert.IsType<OkObjectResult>(await Controller().Create(request));

            _context.ChangeTracker.Clear();
            var saved = _context.Products.Single();
            Assert.Equal(25m, saved.CurrentStock);
            Assert.Equal(12m, saved.CurrentSalePrice);   // the new batch is the oldest with stock, so its price shows
            var batch = _context.MedicineBatches.Single();
            Assert.Equal(("LOT-42", 20m, 20m, 7m, 12m), (batch.BatchNumber, batch.InitialQuantity, batch.RemainingQuantity, batch.UnitCost, batch.UnitSalePrice));
            Assert.Equal(2028, batch.ExpiryDate.Year);
            var line = _context.ShipmentArrivalItems.Single();
            Assert.Equal((20m, 7m, 12m), (line.ItemCount, line.CostPrice, line.SalesPrice));
        }

        [Fact]
        public async Task ReceivedShipment_WithNoBatchNumberOrExpiry_GetsAGeneratedNumberAndNoExpiry()
        {
            var product = await AddProductAsync(stock: 0);

            Assert.IsType<OkObjectResult>(await Controller().Create(Shipment(Received, Line(product, 6))));

            _context.ChangeTracker.Clear();
            var batch = _context.MedicineBatches.Single();
            Assert.StartsWith("SHP-", batch.BatchNumber);
            Assert.Equal(MedicineBatch.NoExpiry, batch.ExpiryDate);
        }

        [Fact]
        public async Task ReceivedShipment_WithNothingOnIt_IsRefused()
        {
            var result = await Controller().Create(Shipment(Received));

            Assert.Contains("at least one item", Error(result));
            Assert.Empty(_context.ShipmentArrivals);
        }

        [Theory]
        [InlineData(Pending)]
        [InlineData(Damaged)]
        public async Task ShipmentThatHasNotArrivedAsGoods_CannotCarryItems(int statusId)
        {
            var product = await AddProductAsync(stock: 5);

            var result = await Controller().Create(Shipment(statusId, Line(product, 10)));

            Assert.Contains("Received", Error(result));
            Assert.Equal(5m, _context.Products.Single().CurrentStock);
            Assert.Empty(_context.ShipmentArrivals);
        }

        [Fact]
        public async Task PendingShipmentWithNoItems_IsJustRecorded()
        {
            Assert.IsType<OkObjectResult>(await Controller().Create(Shipment(Pending)));
            Assert.Single(_context.ShipmentArrivals);
            Assert.Empty(_context.MedicineBatches);
        }

        [Fact]
        public async Task SubmittingTheSameShipmentTwice_AddsTheStockOnce()
        {
            var product = await AddProductAsync(stock: 0);
            var request = Shipment(Received, Line(product, 10));

            var first = Assert.IsType<OkObjectResult>(await Controller().Create(request));
            var second = Assert.IsType<OkObjectResult>(await Controller().Create(request));

            _context.ChangeTracker.Clear();
            Assert.Equal(10m, _context.Products.Single().CurrentStock);
            Assert.Single(_context.ShipmentArrivals);
            Assert.Equal(first.Value!.GetType().GetProperty("id")!.GetValue(first.Value), second.Value!.GetType().GetProperty("id")!.GetValue(second.Value));
        }

        [Theory]
        [InlineData(0, "above zero")]
        [InlineData(-3, "above zero")]
        public async Task LineWithNoQuantity_IsRefusedAndNothingIsSaved(int quantity, string expected)
        {
            var product = await AddProductAsync(stock: 5);

            var result = await Controller().Create(Shipment(Received, Line(product, 4), Line(product, quantity)));

            Assert.Contains(expected, Error(result));
            Assert.Equal(5m, _context.Products.Single().CurrentStock);
            Assert.Empty(_context.MedicineBatches);
        }

        [Fact]
        public async Task LineForAProductThatIsGone_IsRefusedAndTheGoodLinesAreNotKept()
        {
            var product = await AddProductAsync(stock: 5);
            var gone = new ShipmentItemRequest { ProductId = 99999, Quantity = 3, UnitCost = 1, UnitSalePrice = 2 };

            var result = await Controller().Create(Shipment(Received, Line(product, 4), gone));

            Assert.Contains("catalog", Error(result));
            _context.ChangeTracker.Clear();
            Assert.Equal(5m, _context.Products.Single().CurrentStock);
            Assert.Empty(_context.ShipmentArrivals);   // rolled back with the rest
            Assert.Empty(_context.MedicineBatches);
        }

        [Fact]
        public async Task PartDelivery_LeavesThePurchaseOrderIncomplete_AndALaterOneCompletesIt()
        {
            var amoxicillin = await AddProductAsync(stock: 0, name: "Amoxicillin");
            var ibuprofen = await AddProductAsync(stock: 0, name: "Ibuprofen");
            var order = await AddPurchaseOrderAsync("OrderSent", (amoxicillin, 20m), (ibuprofen, 10m));

            // First delivery: all the amoxicillin, none of the ibuprofen.
            var first = Shipment(Received, Line(amoxicillin, 20));
            first.PurchaseOrderId = order.Id;
            Assert.IsType<OkObjectResult>(await Controller().Create(first));

            _context.ChangeTracker.Clear();
            Assert.Equal("ReceivedIncomplete", _context.PurchaseOrders.Single().Status);
            Assert.Equal(20m, _context.PurchaseOrderItems.Single(i => i.ProductId == amoxicillin.Id).ReceivedQuantity);

            // The order is still offered for receiving, and the rest completes it.
            var offered = Assert.IsType<OkObjectResult>(Controller().GetPurchaseOrders().Result);
            Assert.Single((List<PurchaseOrderOptionDto>)offered.Value!);

            var second = Shipment(Received, Line(ibuprofen, 10));
            second.PurchaseOrderId = order.Id;
            Assert.IsType<OkObjectResult>(await Controller().Create(second));

            _context.ChangeTracker.Clear();
            Assert.Equal("ReceivedComplete", _context.PurchaseOrders.Single().Status);
            Assert.Equal(10m, _context.PurchaseOrderItems.Single(i => i.ProductId == ibuprofen.Id).ReceivedQuantity);
            Assert.Empty(((List<PurchaseOrderOptionDto>)Assert.IsType<OkObjectResult>(Controller().GetPurchaseOrders().Result).Value!));
        }

        [Fact]
        public async Task PurchaseOrderNotApprovedYet_CannotBeReceivedAgainst()
        {
            var product = await AddProductAsync(stock: 0);
            var order = await AddPurchaseOrderAsync("PendingApproval", (product, 10m));
            var request = Shipment(Received, Line(product, 10));
            request.PurchaseOrderId = order.Id;

            var result = await Controller().Create(request);

            Assert.Contains("can't be received against", Error(result));
            Assert.Equal(0m, _context.Products.Single().CurrentStock);
        }

        [Fact]
        public async Task PurchaseOrderLines_ListWhatIsStillExpected()
        {
            var product = await AddProductAsync(stock: 0, price: 15m);
            var order = await AddPurchaseOrderAsync("Approved", (product, 30m));

            var lines = (List<ReceivableLineDto>)Assert.IsType<OkObjectResult>((await Controller().GetPurchaseOrderLines(order.Id)).Result).Value!;

            var line = Assert.Single(lines);
            Assert.Equal((30m, 0m, 7m, 15m), (line.Ordered, line.AlreadyReceived, line.UnitCost, line.UnitSalePrice));
        }

        [Fact]
        public async Task OpenedShipment_SaysWhatArrivedFromWhomAndWhoRecordedIt()
        {
            _context.Users.Add(new MercuriusUser { Id = Ghen.ToString(), UserName = "ghen", FirstName = "Ghen", LastName = "Santos", TenantId = TestTenantContext.DefaultTenantId });
            var amoxicillin = await AddProductAsync(stock: 0, name: "Amoxicillin");
            var gauze = await AddProductAsync(stock: 0, name: "Gauze");
            var order = await AddPurchaseOrderAsync("Approved", (amoxicillin, 30m), (gauze, 5m));
            var (june, august) = (new DateTime(2028, 6, 30, 0, 0, 0, DateTimeKind.Utc), new DateTime(2028, 8, 31, 0, 0, 0, DateTimeKind.Utc));
            // One item from two batches, and one that nobody typed a batch for.
            var request = Shipment(Received, Line(amoxicillin, 20, 7, 12, "LOT-1", june), Line(amoxicillin, 10, 7, 12, "LOT-2", august), Line(gauze, 5, 3, 4.5m));
            (request.PurchaseOrderId, request.SupplierId, request.TrackingNumber, request.Notes) = (order.Id, order.SupplierId, "DR-9", "Box 2 was open");

            var opened = await OpenAsync(await RecordAsync(request), ModuleRegistry.Pages.SHIPMENT_VIEW_COSTPRICE, ModuleRegistry.Pages.SHIPMENT_VIEW_SALESPRICE);

            Assert.Equal(("Received", "Norvic Drugs", "Ghen Santos", "DR-9", "Box 2 was open", order.Id, order.OrderNumber),
                (opened.StatusName, opened.SupplierName, opened.RecordedBy, opened.TrackingNumber, opened.Notes, opened.PurchaseOrderId, opened.PurchaseOrderNumber));
            Assert.Equal(new (string, decimal, decimal?, decimal?, string?, DateTime?)[]
            {
                ("Amoxicillin", 20m, 7m, 12m, "LOT-1", june), ("Amoxicillin", 10m, 7m, 12m, "LOT-2", august), ("Gauze", 5m, 3m, 4.5m, null, null)
            }, opened.Items.Select(i => (i.ProductName, i.Quantity, i.UnitCost, i.UnitSalePrice, i.BatchNumber, i.ExpiryDate)));
        }

        [Fact]
        public async Task OpenedShipment_LeavesOutCostAndPrice_ForSomeoneWhoMayNotSeeThem()
        {
            var id = await RecordAsync(Shipment(Received, Line(await AddProductAsync(stock: 0), 6)));

            var nothing = Assert.Single((await OpenAsync(id)).Items);
            Assert.Equal((6m, null, null), (nothing.Quantity, nothing.UnitCost, nothing.UnitSalePrice));
            var cost = Assert.Single((await OpenAsync(id, ModuleRegistry.Pages.SHIPMENT_VIEW_COSTPRICE)).Items);
            Assert.Equal((7m, null), (cost.UnitCost, cost.UnitSalePrice));
            var price = Assert.Single((await OpenAsync(id, ModuleRegistry.Pages.SHIPMENT_VIEW_SALESPRICE)).Items);
            Assert.Equal((null, 12m), (price.UnitCost, price.UnitSalePrice));
        }

        // Batches didn't say which shipment they came with before 2027.
        [Fact]
        public async Task OpenedShipment_FromBeforeBatchesKnewTheirs_FindsThemByTheMoment_UnlessTwoCouldBeMeant()
        {
            var amoxicillin = await AddProductAsync(stock: 0, name: "Amoxicillin");
            var gauze = await AddProductAsync(stock: 0, name: "Gauze");
            var day = new DateTime(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc);
            var first = Shipment(Received, Line(amoxicillin, 20, batch: "LOT-1"), Line(gauze, 5, batch: "G-1"));
            var second = Shipment(Received, Line(gauze, 5, batch: "G-2"));
            first.ArrivalDate = second.ArrivalDate = day;
            var (firstId, secondId) = (await RecordAsync(first), await RecordAsync(second));
            var nobodyTypedOne = Shipment(Received, Line(amoxicillin, 3));
            nobodyTypedOne.ArrivalDate = day.AddDays(1);
            var thirdId = await RecordAsync(nobodyTypedOne);
            await _context.MedicineBatches.ExecuteUpdateAsync(s => s.SetProperty(b => b.StockReceiptId, (int?)null));

            Assert.Equal(new[] { "LOT-1", null }, (await OpenAsync(firstId)).Items.Select(i => i.BatchNumber)); // the gauze could be of either
            Assert.Null(Assert.Single((await OpenAsync(secondId)).Items).BatchNumber);
            Assert.Null(Assert.Single((await OpenAsync(thirdId)).Items).BatchNumber);   // not the one that was made up for it
        }

        [Fact]
        public async Task OpenedShipment_HasNoBatches_InABusinessThatDoesNotKeepThem()
        {
            var id = await RecordAsync(Shipment(Received, Line(await AddProductAsync(stock: 0), 6, batch: "LOT-1")));
            Assert.Equal("LOT-1", Assert.Single((await OpenAsync(id)).Items).BatchNumber);

            _context.Tenants.Add(new Tenant { Id = TestTenantContext.DefaultTenantId, Name = "Hardware", BusinessType = "retail", TracksExpiry = false });
            _context.SaveChanges();
            Assert.Null(Assert.Single((await OpenAsync(id)).Items).BatchNumber);
        }

        [Fact]
        public async Task ShipmentThatWasTakenBack_IsNotFound()
        {
            var id = await RecordAsync(Shipment(Pending));
            Assert.Empty((await OpenAsync(id)).Items);
            await _context.ShipmentArrivals.ExecuteUpdateAsync(s => s.SetProperty(a => a.IsActive, false));
            _context.ChangeTracker.Clear();

            Assert.IsType<NotFoundResult>((await Controller().GetDetail(id)).Result);
            Assert.IsType<NotFoundResult>((await Controller().GetDetail(id + 1)).Result);
        }
    }
}
