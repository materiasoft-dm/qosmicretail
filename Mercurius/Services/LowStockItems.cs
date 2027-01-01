using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Products;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    /// <summary>
    /// The items that sold out or are running out (<see cref="LowStock"/>), most urgent first: for "Add low stock items" on a purchase order, the
    /// dashboard's Stock watch and the line in the bell. Every branch's sales count, as stock is counted for the business as a whole. The brands of one generic
    /// (<see cref="GenericNames.Key"/>, in a category of generics) count as one item: customers take whichever is there.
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
            var soldBefore = await SoldBeforeAsync(unitOfWork, now.AddMonths(-soldOutMonths), ct);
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
                    SupplierId = p.SupplierId ?? p.ProductCategory.SupplierId,
                    p.GenericName, p.BrandName, Category = p.ProductCategory.Name
                }).ToListAsync(ct);
            var suppliers = UsualSuppliers.Names(unitOfWork);
            var low = new List<LowStockItemDto>();
            foreach (var brands in products.GroupBy(p => (GenericNames.IsGenericsCategory(p.Category) ? GenericNames.Key(p.GenericName) : null) ?? $"#{p.Id}"))
            {
                var isGeneric = !brands.Key.StartsWith('#');
                // A brand that was sold below zero has none, it doesn't take from the others.
                var stock = brands.Count() == 1 ? brands.First().CurrentStock : brands.Sum(p => Math.Max(0, p.CurrentStock));
                Dictionary<int, decimal> units;
                DateTime? soldOutUtc = null;
                if (stock > 0)
                {
                    units = brands.Where(p => sold.ContainsKey(p.Id)).ToDictionary(p => p.Id, p => sold[p.Id] - refunded.GetValueOrDefault(p.Id));
                    if (units.Count == 0) continue;
                }
                else
                {
                    // What was sold in the 30 days up to the last sale. Counted from today, an item that sold out three weeks ago would seem to hardly sell.
                    var lines = brands.SelectMany(p => soldBefore[p.Id]).ToList();
                    var last = lines.Count == 0 ? (DateTime?)null : lines.Max(l => l.Date);
                    units = lines.Where(l => l.Date > last!.Value.AddDays(-LowStock.SalesDays)).GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.Units));
                    soldOutUtc = Latest(last, brands.Max(p => p.SoldOutUtc));
                }
                var bestFirst = brands.OrderByDescending(p => units.GetValueOrDefault(p.Id)).ThenByDescending(p => p.SoldOutUtc).ThenBy(p => p.Name).ToList();
                var best = bestFirst[0];
                low.Add(new LowStockItemDto
                {
                    ProductId = best.Id,
                    ProductName = best.Name ?? string.Empty,
                    ProductCode = best.ProductCode ?? string.Empty,
                    GenericName = isGeneric ? best.GenericName : null,
                    Brands = !isGeneric ? new() : bestFirst.Select(p => new LowStockBrandDto
                    {
                        ProductId = p.Id,
                        ProductName = p.Name ?? string.Empty,
                        ProductCode = p.ProductCode ?? string.Empty,
                        BrandName = p.BrandName,
                        UnitCost = seesCost ? p.CurrentCostPrice : null,
                        SupplierId = p.SupplierId
                    }).ToList(),
                    Stock = stock,
                    Warning = brands.Max(p => p.LowStockCount),
                    SoldOutUtc = soldOutUtc,
                    Sold = units.Values.Sum(),
                    OnOrder = brands.Sum(p => onOrder.GetValueOrDefault(p.Id)),
                    UnitCost = seesCost ? best.CurrentCostPrice : null,
                    SupplierId = best.SupplierId,
                    SupplierName = suppliers.GetValueOrDefault(best.SupplierId ?? 0)
                });
            }
            var listed = low.Where(i => i.Stock > 0 || LowStock.SoldOutWithin(i, soldOutMonths, now)).Where(LowStock.IsLow)
                .OrderBy(i => i.Stock > 0).ThenBy(LowStock.DaysLeft).ThenByDescending(i => i.Sold).ThenByDescending(i => i.SoldOutUtc).ToList();
            if (seesCost) await UseLatestDeliveryCostsAsync(unitOfWork, listed, ct);
            return listed;
        }

        // An item's own cost is that of the batch being sold now. What is ordered next costs what the newest delivery did.
        private static async Task UseLatestDeliveryCostsAsync(IUnitOfWork unitOfWork, List<LowStockItemDto> listed, CancellationToken ct)
        {
            var ids = listed.Select(i => i.ProductId).Concat(listed.SelectMany(i => i.Brands).Select(b => b.ProductId)).Distinct().ToList();
            var latest = (await unitOfWork.Query<MedicineBatch>().Where(b => b.IsActive && ids.Contains(b.ProductId))
                    .Select(b => new { b.ProductId, b.ReceivedDate, b.Id, b.UnitCost }).ToListAsync(ct))
                .GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => (decimal?)g.OrderBy(b => b.ReceivedDate).ThenBy(b => b.Id).Last().UnitCost);
            foreach (var item in listed)
            {
                item.UnitCost = latest.GetValueOrDefault(item.ProductId) ?? item.UnitCost;
                foreach (var brand in item.Brands) brand.UnitCost = latest.GetValueOrDefault(brand.ProductId) ?? brand.UnitCost;
            }
        }

        // What was sold of the items there are none of, up to 30 days before the time asked for. What was given back isn't a sale.
        private static async Task<ILookup<int, (int ProductId, DateTime Date, decimal Units)>> SoldBeforeAsync(IUnitOfWork unitOfWork, DateTime since, CancellationToken ct)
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
            return lines.Select(l => (l.ProductId, l.InvoiceDate, Units: l.Quantity - refunded[l.Id].Sum())).Where(l => l.Units > 0).ToLookup(l => l.ProductId);
        }

        private static DateTime? Latest(DateTime? sale, DateTime? loyverse) =>
            (sale > loyverse || loyverse == null ? sale : loyverse) is DateTime latest ? DateTime.SpecifyKind(latest, DateTimeKind.Utc) : null;
    }
}
