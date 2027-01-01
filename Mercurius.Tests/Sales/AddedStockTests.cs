using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Loyverse;
using Mercurius.Shared.Products;
using Mercurius.Shared.Shipments;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Mercurius.Tests.Sales
{
    /// <summary>Deliveries that were typed into Loyverse: the stock they added becomes a purchase order with its shipment.</summary>
    public sealed class AddedStockTests : IDisposable
    {
        private const int Business = TestTenantContext.DefaultTenantId;
        private const int Manila = 8 * 60;
        private static readonly Guid Owner = Guid.NewGuid();
        private static readonly DateOnly Delivered = new(2026, 12, 19);

        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        private readonly MercuriusDbContext _context;
        private readonly EfUnitOfWork _uow;
        private readonly AddedStock _addedStock;
        private readonly Supplier _norvic, _fcc;
        private readonly ProductCategory _branded;

        public AddedStockTests()
        {
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
            _uow = new EfUnitOfWork(_context, TestTenantContext.Instance);
            _addedStock = new AddedStock(_uow);
            Add(new ShipmentArrivalStatus { Id = 2, Name = "Received", IsActive = true, CssClass = "" });
            _norvic = Add(new Supplier { TenantId = Business, Name = "Norvic Drugs", IsActive = true });
            _fcc = Add(new Supplier { TenantId = Business, Name = "FCC", IsActive = true });
            _branded = Add(new ProductCategory { TenantId = Business, Name = "Branded", IsActive = true, SupplierId = _norvic.Id });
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

        private Product Item(string name, decimal stock = 0, int? supplierId = null, bool branded = true) => Add(new Product
        {
            TenantId = Business, Name = name, ProductCode = name, CurrentStock = stock, CurrentCostPrice = 4, CurrentSalePrice = 5, IsActive = true,
            SupplierId = supplierId, ProductCategoryId = branded ? _branded.Id : null
        });

        private Adjustment Typed(Product product, decimal quantity, string reason = LoyverseSyncService.SyncInReason, string? note = null, bool active = true)
        {
            var why = _context.AdjustmentReasons.FirstOrDefault(r => r.Name == reason) ?? Add(new AdjustmentReason { TenantId = Business, Name = reason, IsInbound = true, IsActive = true });
            return Add(new Adjustment
            {
                TenantId = Business, ProductId = product.Id, Quantity = quantity, ReasonId = why.Id, LocationId = 1, IsActive = active,
                AdjustmentDate = new DateTime(2026, 12, 21, 17, 0, 0), Note = note ?? "Stock was 0. Loyverse's count changed 21 Dec 2026 3:05 PM"
            });
        }

        private RecordDeliveryRequest Delivery(params (Adjustment Added, decimal Quantity, decimal? Cost)[] items) => new()
        {
            SyncId = Guid.NewGuid(), SupplierId = _norvic.Id, DeliveredOn = Delivered, ReceiptNumber = " 1165530 ",
            Items = items.Select(i => new DeliveredItemRequest { AddedStockId = i.Added.Id, Quantity = i.Quantity, UnitCost = i.Cost }).ToList()
        };

        private Task<AddedStock.Result> RecordAsync(RecordDeliveryRequest request) => _addedStock.RecordAsync(request, Owner, Manila, default);
        private List<AddedStockDto> ToCheck(bool notDeliveries = false) => _addedStock.Get(notDeliveries, seesCost: true, Manila);

        [Fact]
        public void WhatTheSyncAdded_IsListedWithWhenAndWhereItIsUsuallyBought()
        {
            var biogesic = Item("Biogesic");
            Typed(biogesic, 100);
            Typed(Item("Kojie San", supplierId: _fcc.Id), 6, note: "Stock was 0, Loyverse has 6."); // the older notes don't say when
            Typed(Item("Loose", branded: false), 1);
            Typed(biogesic, 50, LoyverseSyncService.StockInReason); // what was on the shelf at first
            Typed(biogesic, 20, "Stock correction");
            Typed(biogesic, 30, active: false);

            var list = ToCheck();
            Assert.Equal(new[] { ("Kojie San", _fcc.Id), ("Biogesic", (int?)_norvic.Id), ("Loose", null) }, list.Select(a => (a.ProductName, a.SupplierId)));
            Assert.Equal(new DateTime(2026, 12, 21, 15, 5, 0), list[1].AddedAt);
            Assert.Equal(new DateTime(2026, 12, 22, 1, 0, 0), list[0].AddedAt); // when the sync brought it, in the shop's time
            Assert.Equal((100m, 4m), (list[1].Quantity, list[1].UnitCost));
            Assert.Equal(3, _addedStock.CountToCheck());
            Assert.All(_addedStock.Get(false, seesCost: false, Manila), a => Assert.Null(a.UnitCost));
        }

        [Fact]
        public void TheTimeIsReadBack_AsTheSyncWroteIt()
        {
            var changed = new DateTime(2026, 12, 1, 16, 5, 0, DateTimeKind.Utc);
            var note = LoyverseSyncService.StockNote(5, 25, false, true, new LoyverseSyncService.StockChange(changed, null), "DM", changed.AddMinutes(9), Manila);
            Assert.Equal(new DateTime(2026, 12, 2, 0, 5, 0), LoyverseSyncService.CountChangedAt(note));
            Assert.Null(LoyverseSyncService.CountChangedAt(LoyverseSyncService.StockNote(5, 25, false, true, null, null, changed, Manila)));
            Assert.Null(LoyverseSyncService.CountChangedAt(null));
        }

        [Fact]
        public async Task ADelivery_BecomesAnOrderWithItsShipment_AndTheStockStays()
        {
            var biogesic = Item("Biogesic", stock: 112);
            var neozep = Item("Neozep", stock: 30);
            var (first, more, other) = (Typed(biogesic, 100), Typed(biogesic, 12), Typed(neozep, 30));
            var later = Typed(neozep, 5);

            var request = Delivery((first, 100, 3.5m), (more, 12, 3.5m), (other, 40, null)); // of the Neozep, 40 came, though 30 was typed in
            var order = (await RecordAsync(request)).Order!;
            _context.ChangeTracker.Clear();

            Assert.Equal((_norvic.Id, "ReceivedComplete", new DateTime(2026, 12, 18, 16, 0, 0)), (order.SupplierId, order.Status, order.OrderDate));
            Assert.Equal(new[] { (biogesic.Id, 112m, 112m, 3.5m), (neozep.Id, 40m, 40m, 4m) },
                _context.PurchaseOrderItems.OrderBy(i => i.Id).ToList().Select(i => (i.ProductId, i.Quantity, i.ReceivedQuantity!.Value, i.EstimatedUnitCost!.Value)));
            var shipment = _context.ShipmentArrivals.Single();
            Assert.Equal((order.Id, _norvic.Id, "1165530", order.OrderDate, true), (shipment.PurchaseOrderId, shipment.SupplierId, shipment.TrackingNumber, shipment.ShipmentArrivalDate, shipment.IsActive));
            Assert.Equal(new[] { (biogesic.Id, 112m, 3.5m, 5m), (neozep.Id, 40m, 4m, 5m) },
                _context.ShipmentArrivalItems.OrderBy(i => i.Id).ToList().Select(i => (i.ProductId, i.ItemCount, i.CostPrice, i.SalesPrice)));

            Assert.Equal(new[] { 112m, 30m }, _context.Products.OrderBy(p => p.Id).Select(p => p.CurrentStock).ToList());
            Assert.Empty(_context.MedicineBatches);
            Assert.Equal(later.Id, Assert.Single(ToCheck()).Id);

            // Sent again after its answer was lost.
            Assert.Equal(order.Id, (await RecordAsync(request)).Order!.Id);
            Assert.Single(_context.PurchaseOrders);
        }

        [Fact]
        public async Task TheItemsHistory_ShowsTheDeliveryInPlaceOfTheAdjustments()
        {
            var neozep = Item("Neozep", stock: 30);
            var request = Delivery((Typed(neozep, 30), 40, 3));
            Task<ProductHistoryDto?> HistoryAsync(bool opensShipments = true) => new ProductHistoryService(_uow).GetAsync(
                new(neozep.Id, Business, new HashSet<string>(), null, null, 0, 50, ShowCost: true, OpensShipments: opensShipments), default);
            Assert.Equal("Stock added", Assert.Single((await HistoryAsync())!.Events).Title);

            var order = (await RecordAsync(request)).Order!;
            var events = (await HistoryAsync())!.Events;
            var delivery = Assert.Single(events, e => e.StockChange != null);
            Assert.Equal(("Received from Norvic Drugs", 30m), (delivery.Title, delivery.StockChange)); // the stock went up by what was typed in
            Assert.Contains("40 delivered", delivery.Detail);
            Assert.Equal((_context.ShipmentArrivals.Single().Id, $"purchase-orders/{order.Id}"), (delivery.ShipmentId, delivery.Link));
            Assert.Null((await HistoryAsync(opensShipments: false))!.Events.Single(e => e.StockChange != null).ShipmentId);
            Assert.Contains(events, e => e.Link == $"purchase-orders/{order.Id}" && e.Quantity == 40);
        }

        [Fact]
        public async Task WhatSomeoneElseAlreadyDealtWith_StopsTheWholeDelivery()
        {
            var (biogesic, neozep, tuseran) = (Typed(Item("Biogesic"), 10), Typed(Item("Neozep"), 10), Typed(Item("Tuseran"), 10));
            Assert.NotNull((await RecordAsync(Delivery((biogesic, 10, 4)))).Order);
            await _addedStock.SetAsideAsync(new[] { tuseran.Id }, notADelivery: true, default);

            foreach (var taken in new[] { biogesic, tuseran })
            {
                var second = await RecordAsync(Delivery((neozep, 10, 4), (taken, 10, 4)));
                Assert.True(second.Conflict);
                Assert.Null(second.Order);
            }
            Assert.Single(_context.PurchaseOrders);
            Assert.Equal(neozep.Id, Assert.Single(ToCheck()).Id);
        }

        [Fact]
        public async Task TakenBack_ItCanBeCheckedAgain()
        {
            var request = Delivery((Typed(Item("Biogesic", stock: 10), 10), 10, 4));
            var order = (await RecordAsync(request)).Order!;
            Assert.True(_addedStock.IsRecorded(order.Id));

            Assert.NotNull((await _addedStock.UndoAsync(order.Id, Owner, default)).Order);
            _context.ChangeTracker.Clear();
            Assert.False(_context.PurchaseOrders.Single().IsActive);
            Assert.False(_context.ShipmentArrivals.Single().IsActive);
            Assert.Equal(10, _context.Products.Single().CurrentStock);
            Assert.Single(ToCheck());
            Assert.Null((await _addedStock.UndoAsync(order.Id, Owner, default)).Order); // not twice

            Assert.NotEqual(order.Id, (await RecordAsync(request)).Order!.Id);
            Assert.Empty(ToCheck());
        }

        [Fact]
        public async Task ADeliveryOfAnOrder_CountsTowardsIt_AndIsTakenOffAgain()
        {
            var (biogesic, neozep, tuseran) = (Item("Biogesic"), Item("Neozep"), Item("Tuseran"));
            var ordered = Add(new PurchaseOrder
            {
                TenantId = Business, OrderNumber = "PO-1", SupplierId = _norvic.Id, Status = "OrderSent", ApprovedDate = DateTime.UtcNow, SentDate = DateTime.UtcNow, IsActive = true,
                Items = { new() { TenantId = Business, ProductId = biogesic.Id, Quantity = 100 }, new() { TenantId = Business, ProductId = neozep.Id, Quantity = 20 } }
            });
            async Task<(int?, string)> RecordForItAsync(params (Adjustment, decimal, decimal?)[] items)
            {
                var request = Delivery(items);
                request.PurchaseOrderId = ordered.Id;
                var order = (await RecordAsync(request)).Order;
                _context.ChangeTracker.Clear();
                return (order?.Id, _context.PurchaseOrders.Single().Status);
            }
            decimal?[] Received() => _context.PurchaseOrderItems.AsNoTracking().OrderBy(i => i.Id).Select(i => i.ReceivedQuantity).ToArray();

            Assert.Equal((ordered.Id, "ReceivedIncomplete"), await RecordForItAsync((Typed(biogesic, 100), 100, 4), (Typed(tuseran, 5), 5, 4))); // Tuseran wasn't on it
            Assert.Equal(new decimal?[] { 100, null }, Received());
            Assert.Equal((ordered.Id, "ReceivedComplete"), await RecordForItAsync((Typed(neozep, 20), 20, 4)));
            Assert.Equal(2, _context.ShipmentArrivals.Count(s => s.PurchaseOrderId == ordered.Id && s.IsActive));

            // Nothing is left to receive for it.
            var late = Delivery((Typed(neozep, 3), 3, 4));
            late.PurchaseOrderId = ordered.Id;
            Assert.True((await RecordAsync(late)).Conflict);

            Assert.NotNull((await _addedStock.UndoAsync(ordered.Id, Owner, default)).Order);
            _context.ChangeTracker.Clear();
            Assert.Equal((true, "OrderSent"), (_context.PurchaseOrders.Single().IsActive, _context.PurchaseOrders.Single().Status));
            Assert.Equal(new decimal?[] { 0, 0 }, Received());
            Assert.DoesNotContain(_context.ShipmentArrivals, s => s.IsActive);
            Assert.Equal(4, ToCheck().Count);

            // Another supplier's order can't be meant.
            late.SupplierId = _fcc.Id;
            Assert.True((await RecordAsync(late)).Conflict);
        }

        [Fact]
        public async Task NotADelivery_IsListedApart_UntilItIsPutBack()
        {
            var recount = Typed(Item("Biogesic"), 3);
            Assert.Equal(1, await _addedStock.SetAsideAsync(new[] { recount.Id }, notADelivery: true, default));
            Assert.Empty(ToCheck());
            Assert.Equal(recount.Id, Assert.Single(ToCheck(notDeliveries: true)).Id);
            Assert.Equal(0, _addedStock.CountToCheck());

            Assert.Equal(1, await _addedStock.SetAsideAsync(new[] { recount.Id }, notADelivery: false, default));
            Assert.Single(ToCheck());
        }

        [Fact]
        public async Task WhatIsMissingOrWrong_IsSaid()
        {
            var added = Typed(Item("Biogesic"), 10);
            async Task RefusedAsync(string why, Action<RecordDeliveryRequest> change)
            {
                var request = Delivery((added, 10, 4));
                change(request);
                Assert.Contains(why, (await RecordAsync(request)).Error);
            }
            await RefusedAsync("supplier", r => r.SupplierId = 0);
            await RefusedAsync("the day", r => r.DeliveredOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)));
            await RefusedAsync("at least one item", r => r.Items.Clear());
            await RefusedAsync("quantity", r => r.Items[0].Quantity = 0);
            await RefusedAsync("cost", r => r.Items[0].UnitCost = -1);
            Assert.Empty(_context.PurchaseOrders);
        }
    }
}
