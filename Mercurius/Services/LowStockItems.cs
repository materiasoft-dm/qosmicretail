using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    /// <summary>
    /// The items that sell and are running out (<see cref="LowStock"/>), most urgent first: for "Add low stock items" on a purchase order and the
    /// line in the bell. Every branch's sales count, as stock is counted for the business as a whole.
    /// </summary>
    internal static class LowStockItems
    {
        private static readonly string[] OnTheirWay = { "Draft", "PendingApproval", "Approved", "OrderSent", "ReceivedIncomplete" };

        public static async Task<List<LowStockItemDto>> GetAsync(IUnitOfWork unitOfWork, bool seesCost, CancellationToken ct)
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
            var orderedSince = now.AddDays(-LowStock.OrderDays);
            var onOrder = (await (from line in unitOfWork.Query<PurchaseOrderItem>()
                                  join order in unitOfWork.Query<PurchaseOrder>() on line.PurchaseOrderId equals order.Id
                                  where order.IsActive && order.OrderDate >= orderedSince && OnTheirWay.Contains(order.Status)
                                  select new { line.ProductId, line.Quantity, line.ReceivedQuantity }).ToListAsync(ct))
                .GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => Math.Max(0, l.Quantity - (l.ReceivedQuantity ?? 0))));

            var products = await unitOfWork.Query<Product>().Where(p => p.IsActive && p.GCashKind == null)
                .Select(p => new { p.Id, p.Name, p.ProductCode, p.CurrentStock, p.LowStockCount, p.CurrentCostPrice }).ToListAsync(ct);
            return products.Where(p => sold.ContainsKey(p.Id)).Select(p => new LowStockItemDto
            {
                ProductId = p.Id,
                ProductName = p.Name ?? string.Empty,
                ProductCode = p.ProductCode ?? string.Empty,
                Stock = p.CurrentStock,
                Warning = p.LowStockCount,
                Sold = sold[p.Id] - refunded.GetValueOrDefault(p.Id),
                OnOrder = onOrder.GetValueOrDefault(p.Id),
                UnitCost = seesCost ? p.CurrentCostPrice : null
            }).Where(LowStock.IsLow).OrderBy(LowStock.DaysLeft).ThenByDescending(i => i.Sold).ToList();
        }
    }
}
