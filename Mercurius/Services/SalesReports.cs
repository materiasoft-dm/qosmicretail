using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Reports;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    /// <summary>
    /// The sales reports (Reports → Item sales history, Top-selling items). Both count sales by the sale's
    /// date and leave out cancelled sales, like the dashboard; every branch of the tenant is included, like
    /// the Invoices list. Refunds are taken off the sale they belong to (whenever they were made), so "net"
    /// is what those sales finally earned. Amounts follow the till: a line's total is what was charged
    /// (a discounted line keeps <c>CustomTotalPrice</c>), and a refund gives back that line's unit price.
    /// </summary>
    public class SalesReports
    {
        private readonly IUnitOfWork _unitOfWork;

        public SalesReports(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        private sealed record Line(int ItemId, int InvoiceId, int ProductId, decimal Quantity, decimal SalePrice, decimal? CustomTotalPrice,
            decimal CostPrice, bool IsWholeSale, DateTime InvoiceDate, string? InvoiceNumber, string? SourceChannel, string? SourceDeviceName,
            Guid CreatedBy, int? CustomerId, string? DiscountName)
        {
            public decimal Total => ProductHistoryService.LineTotal(Quantity, SalePrice, CustomTotalPrice);
            public decimal RefundValue(decimal refunded) => Quantity == 0 ? 0 : Math.Round(Total / Quantity * refunded, 2);
        }

        private async Task<(List<Line> Lines, Dictionary<int, decimal> Refunded)> LoadAsync(
            DateTime fromUtc, DateTime toUtcExclusive, int? productId, CancellationToken ct)
        {
            var deleted = (int)StatusCollection.InvoiceStatus.Deleted;
            var invoices = _unitOfWork.Query<Invoice>()
                .Where(i => i.StatusId != deleted && i.InvoiceDate >= fromUtc && i.InvoiceDate < toUtcExclusive);
            // All items: without the money passed on in GCash cash-ins and cash-outs, which isn't sales.
            var items = productId.HasValue ? _unitOfWork.Query<InvoiceItem>() : GCashLedger.SaleLines(_unitOfWork);
            if (productId.HasValue) items = items.Where(ii => ii.ProductId == productId.Value);

            var lines = await (
                from item in items
                join invoice in invoices on item.InvoiceId equals invoice.Id
                select new Line(item.Id, invoice.Id, item.ProductId, item.Quantity, item.SalePrice, item.CustomTotalPrice, item.CostPrice,
                    item.IsWholeSale, invoice.InvoiceDate, invoice.InvoiceNumber, invoice.SourceChannel, invoice.SourceDeviceName,
                    invoice.CreatedBy, invoice.CustomerId, item.DiscountName)).ToListAsync(ct);

            // Refunded quantity per sale line, from active refunds of those sales.
            var refundLines = _unitOfWork.Query<InvoiceItemRefund>();
            if (productId.HasValue) refundLines = refundLines.Where(f => f.ProductId == productId.Value);
            var refunded = (await (
                    from f in refundLines
                    join header in _unitOfWork.Query<InvoiceRefund>() on f.InvoiceRefundId equals header.Id
                    join invoice in invoices on f.InvoiceId equals invoice.Id
                    where header.IsActive
                    select new { f.InvoiceItemId, f.Quantity }).ToListAsync(ct))
                .GroupBy(f => f.InvoiceItemId)
                .ToDictionary(g => g.Key, g => g.Sum(f => f.Quantity));
            return (lines, refunded);
        }

        public async Task<ItemSalesReportDto?> ItemSalesAsync(int productId, DateTime fromUtc, DateTime toUtcExclusive, bool showCost, CancellationToken ct)
        {
            var product = await _unitOfWork.Query<Product>().FirstOrDefaultAsync(p => p.Id == productId, ct);
            if (product == null) return null;
            var category = product.ProductCategoryId.HasValue
                ? await _unitOfWork.Query<ProductCategory>().Where(c => c.Id == product.ProductCategoryId.Value).Select(c => c.Name).FirstOrDefaultAsync(ct)
                : null;

            var (lines, refunded) = await LoadAsync(fromUtc, toUtcExclusive, productId, ct);

            var userIds = lines.Where(l => l.CreatedBy != Guid.Empty).Select(l => l.CreatedBy.ToString()).Distinct().ToList();
            var users = userIds.Count == 0 ? new Dictionary<string, string>() : (await _unitOfWork.Query<MercuriusUser>()
                    .Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToListAsync(ct))
                .ToDictionary(u => u.Id, u => ($"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } n) ? n : u.Email ?? "");
            var customerIds = lines.Where(l => l.CustomerId.HasValue).Select(l => l.CustomerId!.Value).Distinct().ToList();
            var customers = customerIds.Count == 0 ? new Dictionary<int, string>() : (await _unitOfWork.Query<Customer>()
                    .Where(c => customerIds.Contains(c.Id)).Select(c => new { c.Id, c.FirstName, c.LastName }).ToListAsync(ct))
                .ToDictionary(c => c.Id, c => $"{c.FirstName} {c.LastName}".Trim());

            return new ItemSalesReportDto
            {
                ProductId = product.Id,
                Name = product.Name ?? "",
                ProductCode = product.ProductCode ?? "",
                CategoryName = category ?? "",
                CurrentStock = product.CurrentStock,
                CurrentSalePrice = product.CurrentSalePrice,
                ShowsCost = showCost,
                Lines = lines.OrderByDescending(l => l.InvoiceDate).ThenByDescending(l => l.ItemId).Select(l =>
                {
                    var refundedQty = refunded.GetValueOrDefault(l.ItemId);
                    return new ItemSaleLineDto
                    {
                        InvoiceId = l.InvoiceId,
                        InvoiceNumber = l.InvoiceNumber ?? "",
                        DateUtc = l.InvoiceDate,
                        Quantity = l.Quantity,
                        UnitPrice = l.Quantity == 0 ? l.SalePrice : Math.Round(l.Total / l.Quantity, 2),
                        Total = l.Total,
                        Discount = Math.Max(0, l.SalePrice * l.Quantity - l.Total),
                        DiscountName = l.DiscountName,
                        RefundedQuantity = refundedQty,
                        RefundedAmount = l.RefundValue(refundedQty),
                        CostTotal = showCost ? l.CostPrice * l.Quantity : null,
                        Channel = ChannelText(l.SourceChannel, l.SourceDeviceName),
                        Customer = l.CustomerId.HasValue ? Blank(customers.GetValueOrDefault(l.CustomerId.Value)) : null,
                        Cashier = Blank(users.GetValueOrDefault(l.CreatedBy.ToString())),
                        IsWholesale = l.IsWholeSale
                    };
                }).ToList()
            };
        }

        public async Task<TopItemsReportDto> TopItemsAsync(DateTime fromUtc, DateTime toUtcExclusive, bool showCost, CancellationToken ct)
        {
            var (lines, refunded) = await LoadAsync(fromUtc, toUtcExclusive, null, ct);
            var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
            var products = productIds.Count == 0 ? new Dictionary<int, Product>() : await _unitOfWork.Query<Product>()
                .Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            var categoryIds = products.Values.Where(p => p.ProductCategoryId.HasValue).Select(p => p.ProductCategoryId!.Value).Distinct().ToList();
            var categories = categoryIds.Count == 0 ? new Dictionary<int, string>() : await _unitOfWork.Query<ProductCategory>()
                .Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name ?? "", ct);

            var rows = lines.GroupBy(l => l.ProductId).Select(g =>
            {
                products.TryGetValue(g.Key, out var p);
                var row = new TopItemRowDto
                {
                    ProductId = g.Key,
                    Name = p?.Name ?? "(deleted item)",
                    ProductCode = p?.ProductCode ?? "",
                    CategoryId = p?.ProductCategoryId,
                    CategoryName = p?.ProductCategoryId is int cid ? categories.GetValueOrDefault(cid) ?? "" : "",
                    CurrentStock = p?.CurrentStock ?? 0,
                    SalesCount = g.Select(l => l.InvoiceId).Distinct().Count(),
                    QuantitySold = g.Sum(l => l.Quantity),
                    QuantityRefunded = g.Sum(l => refunded.GetValueOrDefault(l.ItemId)),
                    Sales = g.Sum(l => l.Total),
                    Refunds = g.Sum(l => l.RefundValue(refunded.GetValueOrDefault(l.ItemId)))
                };
                if (showCost) row.NetCost = g.Sum(l => l.CostPrice * (l.Quantity - refunded.GetValueOrDefault(l.ItemId)));
                return row;
            })
            .OrderByDescending(r => r.NetSales).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

            return new TopItemsReportDto { ShowsCost = showCost, Rows = rows };
        }

        internal static string? ChannelText(string? channel, string? device) => channel switch
        {
            null or "" => null,
            "Web" => "Web till",
            "MobileApp" => string.IsNullOrWhiteSpace(device) ? "Mobile app" : device,
            _ => channel
        };

        private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
