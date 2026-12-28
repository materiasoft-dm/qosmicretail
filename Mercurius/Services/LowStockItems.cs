using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    /// <summary>
    /// The items that sold out or are running out (<see cref="LowStock"/>), most urgent first: for "Add low stock items" on a purchase order and the
    /// line in the bell. Every branch's sales count, as stock is counted for the business as a whole.
    /// </summary>
    internal static class LowStockItems
    {
        private static readonly string[] OnTheirWay = { "Draft", "PendingApproval", "Approved", "OrderSent", "ReceivedIncomplete" };

        public static async Task<List<LowStockItemDto>> GetAsync(IUnitOfWork unitOfWork, bool seesCost, int soldOutMonths, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var deleted = (int)StatusCollection.InvoiceStatus.Deleted;
            var soldSince = now.AddDays(-LowStock.SalesDays);
            var sales = unitOfWork.Query<Invoice>().Where(i => i.StatusId != deleted && i.InvoiceDate >= soldSince);
            // As double: SQLite can't add up decimals.
            var sold = await (from line in unitOfWork.Query<InvoiceItem>()
                              join sale in sales on line.InvoiceId equals sale.Id
                              group (double)line.Quantity by line.ProductId into g
                              select new { g.Key, Units = g.Sum() }).ToDictionaryAsync(g => g.Key, g => (decimal)g.Units, ct);
            var refunded = await (from line in unitOfWork.Query<InvoiceItemRefund>()
                                  join refund in unitOfWork.Query<InvoiceRefund>() on line.InvoiceRefundId equals refund.Id
                                  join sale in sales on line.InvoiceId equals sale.Id
                                  where refund.IsActive
                                  group (double)line.Quantity by line.ProductId into g
                                  select new { g.Key, Units = g.Sum() }).ToDictionaryAsync(g => g.Key, g => (decimal)g.Units, ct);
            var soldOut = await SoldOutAsync(unitOfWork, now.AddMonths(-soldOutMonths), ct);
            var orderedSince = now.AddDays(-LowStock.OrderDays);
            var onOrder = (await (from line in unitOfWork.Query<PurchaseOrderItem>()
                                  join order in unitOfWork.Query<PurchaseOrder>() on line.PurchaseOrderId equals order.Id
                                  where order.IsActive && order.OrderDate >= orderedSince && OnTheirWay.Contains(order.Status)
                                  select new { line.ProductId, line.Quantity, line.ReceivedQuantity }).ToListAsync(ct))
                .GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => Math.Max(0, l.Quantity - (l.ReceivedQuantity ?? 0))));

            var products = await unitOfWork.Query<Product>().Where(p => p.IsActive && p.GCashKind == null)
                .Select(p => new
                {
                    p.Id, p.Name, p.ProductCode, p.CurrentStock, p.LowStockCount, p.CurrentCostPrice, p.SoldOutUtc,
                    SupplierId = p.SupplierId ?? p.ProductCategory.SupplierId
                }).ToListAsync(ct);
            var suppliers = UsualSuppliers.Names(unitOfWork);
            return products.Where(p => p.CurrentStock <= 0 || sold.ContainsKey(p.Id)).Select(p => new LowStockItemDto
            {
                ProductId = p.Id,
                ProductName = p.Name ?? string.Empty,
                ProductCode = p.ProductCode ?? string.Empty,
                Stock = p.CurrentStock,
                Warning = p.LowStockCount,
                SoldOutUtc = p.CurrentStock > 0 ? null : Latest(soldOut.GetValueOrDefault(p.Id).LastSale, p.SoldOutUtc),
                Sold = p.CurrentStock > 0 ? sold[p.Id] - refunded.GetValueOrDefault(p.Id) : soldOut.GetValueOrDefault(p.Id).Sold,
                OnOrder = onOrder.GetValueOrDefault(p.Id),
                UnitCost = seesCost ? p.CurrentCostPrice : null,
                SupplierId = p.SupplierId,
                SupplierName = suppliers.GetValueOrDefault(p.SupplierId ?? 0)
            }).Where(i => i.Stock > 0 || LowStock.SoldOutWithin(i, soldOutMonths, now)).Where(LowStock.IsLow)
                .OrderBy(i => i.Stock > 0).ThenBy(LowStock.DaysLeft).ThenByDescending(i => i.Sold).ThenByDescending(i => i.SoldOutUtc).ToList();
        }

        // Of the items there are none of: their last sale, and what was sold in the 30 days up to it. Counted from today, an item that sold out
        // three weeks ago would seem to hardly sell.
        private static async Task<Dictionary<int, (DateTime? LastSale, decimal Sold)>> SoldOutAsync(IUnitOfWork unitOfWork, DateTime since, CancellationToken ct)
        {
            var deleted = (int)StatusCollection.InvoiceStatus.Deleted;
            var from = since.AddDays(-LowStock.SalesDays);
            var sales = unitOfWork.Query<Invoice>().Where(i => i.StatusId != deleted && i.InvoiceDate >= from);
            var empty = unitOfWork.Query<Product>().Where(p => p.IsActive && p.CurrentStock <= 0);
            var lines = await (from line in unitOfWork.Query<InvoiceItem>()
                               join sale in sales on line.InvoiceId equals sale.Id
                               join product in empty on line.ProductId equals product.Id
                               select new { line.Id, line.ProductId, sale.InvoiceDate, line.Quantity }).ToListAsync(ct);
            var refunded = (await (from line in unitOfWork.Query<InvoiceItemRefund>()
                                   join refund in unitOfWork.Query<InvoiceRefund>() on line.InvoiceRefundId equals refund.Id
                                   join sale in sales on line.InvoiceId equals sale.Id
                                   where refund.IsActive
                                   select new { line.InvoiceItemId, line.Quantity }).ToListAsync(ct)).ToLookup(r => r.InvoiceItemId, r => r.Quantity);
            return lines.Select(l => new { l.ProductId, l.InvoiceDate, Kept = l.Quantity - refunded[l.Id].Sum() }).Where(l => l.Kept > 0).GroupBy(l => l.ProductId)
                .ToDictionary(g => g.Key, g =>
                {
                    var last = g.Max(l => l.InvoiceDate);
                    return ((DateTime?)last, g.Where(l => l.InvoiceDate > last.AddDays(-LowStock.SalesDays)).Sum(l => l.Kept));
                });
        }

        private static DateTime? Latest(DateTime? sale, DateTime? loyverse) =>
            (sale > loyverse || loyverse == null ? sale : loyverse) is DateTime latest ? DateTime.SpecifyKind(latest, DateTimeKind.Utc) : null;
    }
}
