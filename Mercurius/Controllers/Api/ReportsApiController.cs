using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Controllers.Api
{
    [ApiController]
    [Route("api/reports")]
    [Authorize]
    public class ReportsApiController : ControllerBase
    {
        private const int ReceivedStatusId = 2;
        private readonly IUnitOfWork _unitOfWork;

        public ReportsApiController(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        // Supplier price comparison. Mercurius has no supplier price list, so prices come from what was
        // actually bought: each Received shipment line (its unit cost) and each purchase-order line with an
        // estimated unit cost. A supplier's price for an item is the newer of the two. Read-only, so it works
        // offline from the service worker's saved copy once opened; filtering happens on the page.
        // months: how far back to look (0 = all history).
        [HttpGet("supplier-prices")]
        [Authorize(Policy = ModuleRegistry.Pages.REPORT_SUPPLIER_PRICES)]
        public async Task<ActionResult<SupplierPriceReportDto>> SupplierPrices(int months = 12, CancellationToken ct = default)
        {
            DateTime? since = months > 0 ? DateTime.UtcNow.Date.AddMonths(-months) : null;

            var receivedQuery =
                from item in _unitOfWork.Query<ShipmentArrivalItem>()
                join shipment in _unitOfWork.Query<ShipmentArrival>() on item.ShipmentArrivalId equals shipment.Id
                where shipment.IsActive && shipment.ShipmentArrivalStatusId == ReceivedStatusId && shipment.SupplierId != null
                select new { item.ProductId, SupplierId = shipment.SupplierId!.Value, item.CostPrice, item.ItemCount,
                    Date = shipment.ShipmentArrivalDate, shipment.Id, shipment.TrackingNumber, shipment.PurchaseOrderId };
            if (since.HasValue) receivedQuery = receivedQuery.Where(r => r.Date >= since.Value);
            var received = await receivedQuery.ToListAsync(ct);

            var orderedQuery =
                from line in _unitOfWork.Query<PurchaseOrderItem>()
                join order in _unitOfWork.Query<PurchaseOrder>() on line.PurchaseOrderId equals order.Id
                where order.IsActive && order.Status != "Draft" && line.EstimatedUnitCost != null && line.EstimatedUnitCost > 0
                select new { line.ProductId, order.SupplierId, UnitCost = line.EstimatedUnitCost!.Value, Date = order.OrderDate, order.OrderNumber };
            if (since.HasValue) orderedQuery = orderedQuery.Where(o => o.Date >= since.Value);
            var ordered = await orderedQuery.ToListAsync(ct);

            // Shipments against a PO are referred to by the PO's number.
            var poIds = received.Where(r => r.PurchaseOrderId.HasValue).Select(r => r.PurchaseOrderId!.Value).Distinct().ToList();
            var poNumbers = poIds.Count == 0 ? new Dictionary<int, string>() : await _unitOfWork.Query<PurchaseOrder>()
                .Where(po => poIds.Contains(po.Id)).ToDictionaryAsync(po => po.Id, po => po.OrderNumber ?? string.Empty, ct);

            var cells = new Dictionary<(int ProductId, int SupplierId), SupplierPriceCellDto>();
            foreach (var group in received.GroupBy(r => (r.ProductId, r.SupplierId)))
            {
                // Latest shipment first; within one shipment, the last line entered.
                var latest = group.OrderByDescending(r => r.Date).ThenByDescending(r => r.Id).First();
                var reference = latest.PurchaseOrderId.HasValue && poNumbers.TryGetValue(latest.PurchaseOrderId.Value, out var number) && number.Length > 0
                    ? number
                    : !string.IsNullOrWhiteSpace(latest.TrackingNumber) ? latest.TrackingNumber : $"Shipment {latest.Id}";
                cells[group.Key] = new SupplierPriceCellDto
                {
                    SupplierId = group.Key.SupplierId,
                    UnitCost = latest.CostPrice,
                    Date = latest.Date,
                    Source = SupplierPriceSources.Received,
                    Reference = reference,
                    MinReceivedCost = group.Min(r => r.CostPrice),
                    MaxReceivedCost = group.Max(r => r.CostPrice),
                    UnitsReceived = group.Sum(r => r.ItemCount),
                    TimesReceived = group.Select(r => r.Id).Distinct().Count(),
                    LastReceivedDate = latest.Date
                };
            }
            foreach (var group in ordered.GroupBy(o => (o.ProductId, o.SupplierId)))
            {
                var latest = group.OrderByDescending(o => o.Date).First();
                if (cells.TryGetValue(group.Key, out var cell))
                {
                    // A newer quote replaces the last received price; the received history stays on the cell.
                    if (latest.Date.Date <= cell.Date.Date) continue;
                    cell.UnitCost = latest.UnitCost;
                    cell.Date = latest.Date;
                    cell.Source = SupplierPriceSources.Ordered;
                    cell.Reference = latest.OrderNumber ?? string.Empty;
                }
                else
                {
                    cells[group.Key] = new SupplierPriceCellDto
                    {
                        SupplierId = group.Key.SupplierId,
                        UnitCost = latest.UnitCost,
                        Date = latest.Date,
                        Source = SupplierPriceSources.Ordered,
                        Reference = latest.OrderNumber ?? string.Empty
                    };
                }
            }

            var productIds = cells.Keys.Select(k => k.ProductId).Distinct().ToList();
            var supplierIds = cells.Keys.Select(k => k.SupplierId).Distinct().ToList();

            var products = productIds.Count == 0 ? new List<Product>() : await _unitOfWork.Query<Product>()
                .Where(p => p.IsActive && productIds.Contains(p.Id)).ToListAsync(ct);
            var categoryIds = products.Where(p => p.ProductCategoryId.HasValue).Select(p => p.ProductCategoryId!.Value).Distinct().ToList();
            var categories = categoryIds.Count == 0 ? new Dictionary<int, string>() : await _unitOfWork.Query<ProductCategory>()
                .Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name ?? string.Empty, ct);
            var suppliers = supplierIds.Count == 0 ? new List<Supplier>() : await _unitOfWork.Query<Supplier>()
                .Where(s => supplierIds.Contains(s.Id)).ToListAsync(ct);
            var knownSuppliers = suppliers.Select(s => s.Id).ToHashSet();
            var cellsByProduct = cells.Where(kv => knownSuppliers.Contains(kv.Key.SupplierId)).ToLookup(kv => kv.Key.ProductId, kv => kv.Value);

            var rows = products
                .Select(p => new SupplierPriceRowDto
                {
                    ProductId = p.Id,
                    Name = p.Name ?? string.Empty,
                    ProductCode = p.ProductCode ?? string.Empty,
                    CategoryId = p.ProductCategoryId,
                    CategoryName = p.ProductCategoryId.HasValue && categories.TryGetValue(p.ProductCategoryId.Value, out var c) ? c : string.Empty,
                    CurrentStock = p.CurrentStock,
                    LowStockCount = p.LowStockCount,
                    CurrentCostPrice = p.CurrentCostPrice,
                    CurrentSalePrice = p.CurrentSalePrice,
                    Prices = cellsByProduct[p.Id].ToList()
                })
                .Where(r => r.Prices.Count > 0)
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Ok(new SupplierPriceReportDto
            {
                SinceUtc = since,
                Suppliers = suppliers.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(s => new SupplierPriceColumnDto { Id = s.Id, Name = s.Name ?? string.Empty, IsActive = s.IsActive }).ToList(),
                Rows = rows
            });
        }
    }
}
