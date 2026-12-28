using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Shipments;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services.Loyverse
{
    /// <summary>
    /// Deliveries of a shop that still runs on Loyverse. Staff type them in there, and the sync can only bring them here as adjustments
    /// ("Loyverse stock sync"). Here someone says which of those were a delivery: they become a purchase order with its shipment, or a shipment of
    /// the order that was made for them, which stand in the place of the adjustments from then on (Adjustment.ShipmentArrivalId), in the item's
    /// history and on the Adjustments page.
    /// The stock doesn't move, because the adjustments already moved it. There is no batch either: Loyverse's sales don't take from batches, so
    /// one would never run out.
    /// </summary>
    public class AddedStock
    {
        private const int Received = 2; // ShipmentArrivalStatuses, seeded by Program.cs

        private readonly IUnitOfWork _unitOfWork;

        public AddedStock(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        // Not the opening stock ("Migration from Loyverse"), which was on the shelf before Mercurius was there.
        private IQueryable<Adjustment> Unrecorded() =>
            _unitOfWork.Query<Adjustment>().Where(a => a.IsActive && a.ShipmentArrivalId == null && a.Reason.Name == LoyverseSyncService.SyncInReason);

        public int CountToCheck() => Unrecorded().Count(a => !a.NotADelivery);

        /// <summary>Whether a delivery of this order was recorded here, so that it can be undone.</summary>
        public bool IsRecorded(int purchaseOrderId) => Recorded(purchaseOrderId).Any();

        private IQueryable<Adjustment> Recorded(int purchaseOrderId) =>
            _unitOfWork.Query<Adjustment>().Where(a => a.ShipmentArrival!.PurchaseOrderId == purchaseOrderId);

        public List<AddedStockDto> Get(bool notDeliveries, bool seesCost, int utcOffsetMinutes)
        {
            var added = Unrecorded().Where(a => a.NotADelivery == notDeliveries).Select(a => new
            {
                a.Id, a.Note, a.AdjustmentDate, a.Quantity, a.ProductId, a.Product.Name, a.Product.ProductCode, a.Product.CurrentCostPrice,
                SupplierId = a.Product.SupplierId ?? a.Product.ProductCategory.SupplierId
            }).ToList();
            return added.Select(a => new AddedStockDto
            {
                Id = a.Id,
                AddedAt = LoyverseSyncService.CountChangedAt(a.Note) ?? a.AdjustmentDate.AddMinutes(utcOffsetMinutes),
                ProductId = a.ProductId,
                ProductName = a.Name ?? string.Empty,
                ProductCode = a.ProductCode ?? string.Empty,
                Quantity = a.Quantity,
                UnitCost = seesCost ? a.CurrentCostPrice ?? 0 : null,
                SupplierId = a.SupplierId
            }).OrderByDescending(a => a.AddedAt).ThenBy(a => a.ProductName).ToList();
        }

        /// <summary>Conflict: somebody else was first, so the list on the screen is out of date.</summary>
        public sealed record Result(PurchaseOrder? Order, string? Error = null, bool Conflict = false);

        private static readonly Result AlreadyDone = new(null, "Some of these items were already dealt with. The list has been loaded again.", true);
        private static readonly Result OrderClosed = new(null, "That order isn't open any more. The list has been loaded again.", true);
        private static readonly Result NothingToUndo = new(null, "This order wasn't recorded from stock added in Loyverse, or that was already undone.");

        public async Task<Result> RecordAsync(RecordDeliveryRequest request, Guid userId, int utcOffsetMinutes, CancellationToken ct)
        {
            if (request.SyncId == Guid.Empty) return new(null, "Load the page again, and then save the delivery.");
            if (_unitOfWork.Query<ShipmentArrival>().FirstOrDefault(s => s.SyncId == request.SyncId) is { } before)
                return new(await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(before.PurchaseOrderId ?? 0, ct));

            var delivered = DateTime.SpecifyKind(request.DeliveredOn.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc).AddMinutes(-utcOffsetMinutes);
            var now = DateTime.UtcNow;
            if (request.Items.Count == 0) return new(null, "Choose at least one item that was delivered.");
            if (request.Items.Any(i => i.Quantity <= 0)) return new(null, "Every item needs a quantity above zero.");
            if (request.Items.Any(i => i.UnitCost < 0)) return new(null, "A cost can't be negative.");
            if (delivered > now || delivered.Year < 2000) return new(null, "Choose the day it was delivered.");
            if (request.ReceiptNumber?.Trim().Length > MaxReceiptNumber) return new(null, $"The receipt number can be at most {MaxReceiptNumber} characters.");
            if (!_unitOfWork.Query<Supplier>().Any(s => s.Id == request.SupplierId)) return new(null, "Choose the supplier.");
            var order = request.PurchaseOrderId is int orderId ? await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(orderId, ct) : null;
            if (request.PurchaseOrderId != null && (order is not { IsActive: true } || order.SupplierId != request.SupplierId
                || !StockReceiving.ReceivablePurchaseOrderStatuses.Contains(order.Status))) return OrderClosed;

            var ids = request.Items.Select(i => i.AddedStockId).Distinct().ToList();
            var added = Unrecorded().Where(a => ids.Contains(a.Id) && !a.NotADelivery)
                .Select(a => new { a.Id, a.ProductId, a.LocationId, a.Product.CurrentCostPrice, a.Product.CurrentSalePrice }).ToDictionary(a => a.Id);
            if (added.Count != request.Items.Count) return AlreadyDone;

            // An item that was typed in twice (10, and later 2 more) is one line on the order.
            var lines = request.Items.Select(i => (Item: added[i.AddedStockId], i.Quantity, i.UnitCost))
                .GroupBy(l => (l.Item.ProductId, Cost: l.UnitCost ?? l.Item.CurrentCostPrice ?? 0, Price: l.Item.CurrentSalePrice ?? 0))
                .Select(g => (g.Key.ProductId, g.Key.Cost, g.Key.Price, Quantity: g.Sum(l => l.Quantity))).ToList();

            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                if (order == null)
                {
                    // Without a date for approved or sent, because nobody did that here (IsMadeHere).
                    order = new PurchaseOrder
                    {
                        OrderNumber = $"PO-{request.DeliveredOn:yyyyMMdd}-{Guid.NewGuid().ToString()[..4].ToUpperInvariant()}",
                        SupplierId = request.SupplierId,
                        Status = StockReceiving.PurchaseOrderReceivedComplete,
                        OrderDate = delivered,
                        Notes = "Recorded from stock added in Loyverse.",
                        CreatedDate = now,
                        CreatedBy = userId,
                        Items = lines.Select(l => new PurchaseOrderItem { ProductId = l.ProductId, Quantity = l.Quantity, ReceivedQuantity = l.Quantity, EstimatedUnitCost = l.Cost }).ToList()
                    };
                    await _unitOfWork.Repository<PurchaseOrder>().AddAsync(order, ct);
                    await _unitOfWork.SaveChangesAsync(ct);
                }
                else
                {
                    await StockReceiving.UpdatePurchaseOrderAsync(_unitOfWork, order, lines.Select(l => (l.ProductId, l.Quantity)), ct);
                }
                var shipment = new ShipmentArrival
                {
                    SyncId = request.SyncId,
                    SupplierId = request.SupplierId,
                    PurchaseOrderId = order.Id,
                    ShipmentArrivalStatusId = Received,
                    ShipmentArrivalDate = delivered,
                    TrackingNumber = request.ReceiptNumber?.Trim() ?? string.Empty,
                    Notes = string.Empty,
                    LocationId = added.Values.First().LocationId,
                    CreatedDate = now,
                    CreatedBy = userId,
                    IsActive = true
                };
                await _unitOfWork.Repository<ShipmentArrival>().AddAsync(shipment, ct);
                await _unitOfWork.SaveChangesAsync(ct);
                foreach (var line in lines)
                {
                    await _unitOfWork.Repository<ShipmentArrivalItem>().AddAsync(new ShipmentArrivalItem
                    {
                        ShipmentArrivalId = shipment.Id, ProductId = line.ProductId, ItemCount = line.Quantity, CostPrice = line.Cost, SalesPrice = line.Price
                    }, ct);
                }
                await _unitOfWork.SaveChangesAsync(ct);

                // Decided by the database, so two people who save the same items at the same moment can't both have them.
                var taken = await _unitOfWork.Query<Adjustment>().Where(a => ids.Contains(a.Id) && a.ShipmentArrivalId == null && !a.NotADelivery)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.ShipmentArrivalId, shipment.Id), ct);
                if (taken != ids.Count)
                {
                    await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                    return AlreadyDone;
                }
                await _unitOfWork.CommitTransactionAsync(ct);
                return new(order);
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }
        }

        /// <summary>An order that was made for its delivery, afterwards. One that somebody ordered with was approved first.</summary>
        private static bool IsMadeHere(PurchaseOrder order) => order.ApprovedDate == null;

        /// <summary>
        /// Takes the recorded deliveries of an order back: they are gone from the lists, and so is the order if it was made for them. What they were
        /// made of can be checked again.
        /// </summary>
        public async Task<Result> UndoAsync(int purchaseOrderId, Guid userId, CancellationToken ct)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(purchaseOrderId, ct);
            var shipments = Recorded(purchaseOrderId).Select(a => a.ShipmentArrivalId!.Value).Distinct().ToList();
            if (order is not { IsActive: true } || shipments.Count == 0) return NothingToUndo;

            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                var now = DateTime.UtcNow;
                if (await Recorded(purchaseOrderId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ShipmentArrivalId, (int?)null), ct) == 0)
                {
                    await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                    return NothingToUndo;
                }
                foreach (var shipment in await _unitOfWork.Repository<ShipmentArrival>().FindAsync(s => shipments.Contains(s.Id), ct))
                {
                    // The same delivery can be saved again, so what identified this one is free again.
                    (shipment.IsActive, shipment.SyncId, shipment.UpdatedDate, shipment.UpdatedBy) = (false, null, now, userId);
                    await _unitOfWork.Repository<ShipmentArrival>().UpdateAsync(shipment, ct);
                }
                if (IsMadeHere(order))
                {
                    order.IsActive = false;
                }
                else
                {
                    var items = _unitOfWork.Query<ShipmentArrivalItem>().Where(i => shipments.Contains(i.ShipmentArrivalId)).Select(i => new { i.ProductId, i.ItemCount }).ToList();
                    await StockReceiving.UpdatePurchaseOrderAsync(_unitOfWork, order, items.Select(i => (i.ProductId, -i.ItemCount)), ct);
                    // Unless something of it was received another way, it is waiting for its delivery again.
                    if (!_unitOfWork.Query<PurchaseOrderItem>().Any(l => l.PurchaseOrderId == order.Id && l.ReceivedQuantity > 0))
                        order.Status = order.SentDate == null ? "Approved" : "OrderSent";
                }
                order.UpdatedDate = now;
                await _unitOfWork.Repository<PurchaseOrder>().UpdateAsync(order, ct);
                await _unitOfWork.SaveChangesAsync(ct);
                await _unitOfWork.CommitTransactionAsync(ct);
                return new(order);
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }
        }

        /// <summary>Marks stock that didn't come with a delivery (a recount), or puts it back to be checked. How many it changed.</summary>
        public Task<int> SetAsideAsync(IReadOnlyCollection<int> ids, bool notADelivery, CancellationToken ct) =>
            Unrecorded().Where(a => ids.Contains(a.Id) && a.NotADelivery != notADelivery).ExecuteUpdateAsync(s => s.SetProperty(a => a.NotADelivery, notADelivery), ct);

        private const int MaxReceiptNumber = 500;
    }
}
