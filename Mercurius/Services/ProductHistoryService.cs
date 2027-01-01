using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Products;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    /// <summary>
    /// The item page's History tab: one product's sales, refunds, stock adjustments, deliveries, purchase
    /// orders, manual batches and edits, merged newest first. Read-only and built from existing records:
    /// <list type="bullet">
    /// <item>A refund that put stock back also wrote a "Refund" adjustment; that adjustment is folded into the
    /// refund event (so it isn't counted twice).</item>
    /// <item>A delivery also starts a batch; only batches added by hand (Batches page) are their own event.</item>
    /// <item>Stock added in Loyverse that was recorded as a delivery (AddedStock) is that delivery, no longer an adjustment.</item>
    /// <item>Edits come from the audit trail. Every sale also updates the product row (stock), so only rows
    /// that changed something a person would call "the item" (name, prices, SKU, ...) are shown.</item>
    /// </list>
    /// </summary>
    public class ProductHistoryService
    {
        private const int ReceivedShipmentStatusId = 2;

        // Product columns that move on their own (stock, concurrency stamps, timestamps) — never an "edit".
        private static readonly HashSet<string> IgnoredFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "CurrentStock", "Version", "DetailsVersion", "UpdatedDate", "UpdatedBy", "CreateDate", "CreatedBy",
            "SyncId", "TenantId", "Id"
        };

        // What these say about the item's cost is only for people who may see it.
        private static readonly HashSet<string> CostFields = new(StringComparer.OrdinalIgnoreCase) { "CurrentCostPrice", "MarkUpPercentage" };

        private static readonly Dictionary<string, string> FieldLabels = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Name"] = "Name",
            ["GenericName"] = "Generic name",
            ["BrandName"] = "Brand",
            ["ProductCode"] = "SKU",
            ["Barcode"] = "Barcode",
            ["ProductCategoryId"] = "Category",
            ["SupplierId"] = "Usual supplier",
            ["CurrentSalePrice"] = "Sale price",
            ["CurrentCostPrice"] = "Cost price",
            ["WholesalePrice"] = "Wholesale price",
            ["MarkUpPercentage"] = "Markup %",
            ["LowStockCount"] = "Low stock warning",
            ["LeadTimeDays"] = "Lead time (days)",
            ["IsActive"] = "Active",
            ["Description"] = "Description",
            ["Note"] = "Remarks",
            ["CustomWarning"] = "Custom warning",
            ["Model"] = "Model",
            ["ImageFilename"] = "Photo",
        };

        private readonly IUnitOfWork _unitOfWork;

        public ProductHistoryService(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        public sealed record Request(int ProductId, int TenantId, ISet<string> Kinds, DateTime? FromUtc, DateTime? ToUtcExclusive,
            int Skip, int Take, bool ShowCost, bool TracksExpiry = true, bool OpensShipments = true);

        public async Task<ProductHistoryDto?> GetAsync(Request r, CancellationToken ct)
        {
            var product = await _unitOfWork.Query<Product>().Where(p => p.Id == r.ProductId)
                .Select(p => new { p.Id }).FirstOrDefaultAsync(ct);
            if (product == null) return null;

            var events = new List<ProductHistoryEventDto>();
            var userIds = new HashSet<string>();
            // Who did it is resolved in one go at the end: events keep the user id in By until then.
            void AddUser(Guid id) { if (id != Guid.Empty) userIds.Add(id.ToString()); }

            bool InRange(DateTime d) => (!r.FromUtc.HasValue || d >= r.FromUtc.Value) && (!r.ToUtcExclusive.HasValue || d < r.ToUtcExclusive.Value);
            var since = r.FromUtc ?? DateTime.MinValue;
            var until = r.ToUtcExclusive ?? DateTime.MaxValue;

            // ---- Sales (cancelled ones too, dimmed: they did happen, and Loyverse put the stock back)
            var sales = await (
                from item in _unitOfWork.Query<InvoiceItem>()
                join invoice in _unitOfWork.Query<Invoice>() on item.InvoiceId equals invoice.Id
                where item.ProductId == r.ProductId && invoice.InvoiceDate >= since && invoice.InvoiceDate < until
                select new
                {
                    item.Id, item.Quantity, item.SalePrice, item.CustomTotalPrice, item.DiscountName, item.CostPrice, item.IsWholeSale,
                    InvoiceId = invoice.Id, invoice.InvoiceNumber, invoice.InvoiceDate, invoice.StatusId, invoice.SourceChannel,
                    invoice.SourceDeviceName, invoice.CreatedBy, invoice.CustomerId
                }).ToListAsync(ct);
            foreach (var s in sales)
            {
                var total = LineTotal(s.Quantity, s.SalePrice, s.CustomTotalPrice);
                var cancelled = s.StatusId == (int)StatusCollection.InvoiceStatus.Deleted;
                AddUser(s.CreatedBy);
                events.Add(new ProductHistoryEventDto
                {
                    Kind = ProductHistoryKinds.Sale,
                    DateUtc = s.InvoiceDate,
                    Title = s.IsWholeSale ? "Sold (wholesale)" : "Sold",
                    Detail = Join(s.InvoiceNumber, ChannelText(s.SourceChannel, s.SourceDeviceName),
                        $"{Qty(s.Quantity)} × {Money(s.Quantity == 0 ? s.SalePrice : total / s.Quantity)}", s.DiscountName),
                    StockChange = -s.Quantity,
                    Amount = total,
                    AmountLabel = "Charged",
                    Link = $"invoices/{s.InvoiceId}",
                    Reference = s.InvoiceNumber,
                    By = s.CreatedBy == Guid.Empty ? null : s.CreatedBy.ToString(),
                    Tag = cancelled ? "Cancelled" : null
                });
            }

            // ---- Refunds (active refund headers only: a refund cancelled in Loyverse keeps an inactive, empty header)
            var refunds = await (
                from line in _unitOfWork.Query<InvoiceItemRefund>()
                join header in _unitOfWork.Query<InvoiceRefund>() on line.InvoiceRefundId equals header.Id
                join item in _unitOfWork.Query<InvoiceItem>() on line.InvoiceItemId equals item.Id
                where line.ProductId == r.ProductId && header.IsActive && line.DateRefunded >= since && line.DateRefunded < until
                select new
                {
                    line.Id, line.Quantity, line.DateRefunded, line.Remarks, line.WasRestocked, line.RefundReasonId, line.InvoiceId,
                    header.RefundNumber, header.RefundedByUserId, SoldQuantity = item.Quantity, item.SalePrice, item.CustomTotalPrice
                }).ToListAsync(ct);
            var reasonIds = refunds.Select(x => x.RefundReasonId).Distinct().ToList();
            var refundReasons = reasonIds.Count == 0 ? new Dictionary<int, string>() : await _unitOfWork.Query<RefundReason>()
                .Where(x => reasonIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name ?? "", ct);
            foreach (var f in refunds)
            {
                var soldTotal = LineTotal(f.SoldQuantity, f.SalePrice, f.CustomTotalPrice);
                AddUser(f.RefundedByUserId);
                events.Add(new ProductHistoryEventDto
                {
                    Kind = ProductHistoryKinds.Refund,
                    DateUtc = f.DateRefunded,
                    Title = f.WasRestocked ? "Refunded, back on the shelf" : "Refunded, not restocked",
                    Detail = Join(f.RefundNumber, refundReasons.GetValueOrDefault(f.RefundReasonId)),
                    Note = Blank(f.Remarks),
                    StockChange = f.WasRestocked ? f.Quantity : 0,
                    Quantity = f.Quantity,
                    Amount = f.SoldQuantity == 0 ? null : Math.Round(soldTotal / f.SoldQuantity * f.Quantity, 2),
                    AmountLabel = "Given back",
                    Link = $"invoices/{f.InvoiceId}",
                    Reference = f.RefundNumber,
                    By = f.RefundedByUserId == Guid.Empty ? null : f.RefundedByUserId.ToString()
                });
            }

            // ---- Stock adjustments (manual, Loyverse stock sync, cancellations; a refund's restock is shown on the refund, a delivery's stock on the delivery)
            var adjustments = await _unitOfWork.Query<Adjustment>()
                .Where(a => a.ProductId == r.ProductId && a.InvoiceItemRefundId == null && a.ShipmentArrivalId == null && a.AdjustmentDate >= since && a.AdjustmentDate < until)
                .Select(a => new { a.Id, a.AdjustmentDate, a.Quantity, a.Note, a.ReasonId, a.CreatedBy, a.IsActive })
                .ToListAsync(ct);
            var approvers = await _unitOfWork.Query<StockChange>().Where(c => c.ProductId == r.ProductId && c.AdjustmentId != null && c.DecidedBy != null)
                .ToDictionaryAsync(c => c.AdjustmentId!.Value, c => c.DecidedBy!.Value, ct);
            var adjustmentReasonIds = adjustments.Select(a => a.ReasonId).Distinct().ToList();
            var adjustmentReasons = adjustmentReasonIds.Count == 0 ? new Dictionary<int, AdjustmentReason>() : await _unitOfWork.Query<AdjustmentReason>()
                .Where(x => adjustmentReasonIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            foreach (var a in adjustments)
            {
                var reason = adjustmentReasons.GetValueOrDefault(a.ReasonId);
                var inbound = reason?.IsInbound ?? false;
                AddUser(a.CreatedBy);
                if (approvers.TryGetValue(a.Id, out var approver)) AddUser(approver);
                events.Add(new ProductHistoryEventDto
                {
                    Kind = ProductHistoryKinds.Adjustment,
                    DateUtc = a.AdjustmentDate,
                    Title = inbound ? "Stock added" : "Stock removed",
                    Detail = reason?.Name,
                    Note = Blank(a.Note),
                    StockChange = inbound ? a.Quantity : -a.Quantity,
                    Link = "adjustments",
                    By = a.CreatedBy == Guid.Empty ? null : a.CreatedBy.ToString(),
                    ApprovedBy = approver == Guid.Empty ? null : approver.ToString(),
                    Tag = a.IsActive ? null : "Voided"
                });
            }

            // ---- Deliveries (shipments recorded as Received)
            var received = await (
                from item in _unitOfWork.Query<ShipmentArrivalItem>()
                join shipment in _unitOfWork.Query<ShipmentArrival>() on item.ShipmentArrivalId equals shipment.Id
                where item.ProductId == r.ProductId && shipment.IsActive && shipment.ShipmentArrivalStatusId == ReceivedShipmentStatusId
                      && shipment.ShipmentArrivalDate >= since && shipment.ShipmentArrivalDate < until
                select new
                {
                    item.ItemCount, item.CostPrice, item.SalesPrice, shipment.Id, shipment.ShipmentArrivalDate, shipment.SupplierId,
                    shipment.PurchaseOrderId, shipment.TrackingNumber, shipment.Notes, shipment.CreatedBy
                }).ToListAsync(ct);

            // ---- Purchase orders
            var ordered = await (
                from line in _unitOfWork.Query<PurchaseOrderItem>()
                join order in _unitOfWork.Query<PurchaseOrder>() on line.PurchaseOrderId equals order.Id
                where line.ProductId == r.ProductId && order.IsActive && order.Status != "Draft" && order.OrderDate >= since && order.OrderDate < until
                select new
                {
                    line.Quantity, line.EstimatedUnitCost, line.ReceivedQuantity, order.Id, order.OrderNumber, order.OrderDate,
                    order.Status, order.SupplierId, order.Notes, order.CreatedBy
                }).ToListAsync(ct);

            var supplierIds = received.Where(x => x.SupplierId.HasValue).Select(x => x.SupplierId!.Value)
                .Concat(ordered.Select(o => o.SupplierId)).Distinct().ToList();
            var suppliers = supplierIds.Count == 0 ? new Dictionary<int, string>() : await _unitOfWork.Query<Supplier>()
                .Where(s => supplierIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name ?? "", ct);
            var poIds = received.Where(x => x.PurchaseOrderId.HasValue).Select(x => x.PurchaseOrderId!.Value).Distinct().ToList();
            var poNumbers = poIds.Count == 0 ? new Dictionary<int, string>() : await _unitOfWork.Query<PurchaseOrder>()
                .Where(p => poIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.OrderNumber ?? "", ct);

            // Recorded from stock added in Loyverse: the stock went up by what was typed there, which isn't always what was delivered.
            var receivedIds = received.Select(d => d.Id).Distinct().ToList();
            var typedIn = (await _unitOfWork.Query<Adjustment>().Where(a => a.ProductId == r.ProductId && a.ShipmentArrivalId != null && receivedIds.Contains(a.ShipmentArrivalId.Value))
                .Select(a => new { ShipmentId = a.ShipmentArrivalId!.Value, a.Quantity }).ToListAsync(ct)).GroupBy(a => a.ShipmentId).ToDictionary(g => g.Key, g => g.Sum(a => a.Quantity));

            foreach (var d in received)
            {
                var supplier = d.SupplierId.HasValue ? suppliers.GetValueOrDefault(d.SupplierId.Value) : null;
                var poNumber = d.PurchaseOrderId.HasValue ? poNumbers.GetValueOrDefault(d.PurchaseOrderId.Value) : null;
                AddUser(d.CreatedBy);
                var stockChange = d.ItemCount;
                if (typedIn.Remove(d.Id, out var typed)) stockChange += typed - received.Where(x => x.Id == d.Id).Sum(x => x.ItemCount);
                events.Add(new ProductHistoryEventDto
                {
                    Kind = ProductHistoryKinds.Received,
                    DateUtc = d.ShipmentArrivalDate,
                    Title = string.IsNullOrEmpty(supplier) ? "Delivery received" : $"Received from {supplier}",
                    Detail = Join(string.IsNullOrEmpty(poNumber) ? null : $"PO {poNumber}", Blank(d.TrackingNumber),
                        stockChange == d.ItemCount ? null : $"{Qty(d.ItemCount)} delivered", $"sells at {Money(d.SalesPrice)}"),
                    Note = Blank(d.Notes),
                    StockChange = stockChange,
                    Amount = r.ShowCost ? d.CostPrice : null,
                    AmountLabel = r.ShowCost ? "Unit cost" : null,
                    Link = d.PurchaseOrderId.HasValue ? $"purchase-orders/{d.PurchaseOrderId}" : r.OpensShipments ? "shipments" : null,
                    ShipmentId = r.OpensShipments ? d.Id : null,
                    Reference = poNumber,
                    By = d.CreatedBy == Guid.Empty ? null : d.CreatedBy.ToString()
                });
            }

            foreach (var o in ordered)
            {
                var supplier = suppliers.GetValueOrDefault(o.SupplierId);
                AddUser(o.CreatedBy);
                events.Add(new ProductHistoryEventDto
                {
                    Kind = ProductHistoryKinds.PurchaseOrder,
                    DateUtc = o.OrderDate,
                    Title = string.IsNullOrEmpty(supplier) ? "Ordered" : $"Ordered from {supplier}",
                    Detail = Join(o.OrderNumber, PurchaseOrderStatusText(o.Status),
                        o.ReceivedQuantity is > 0 ? $"{Qty(o.ReceivedQuantity.Value)} received so far" : null),
                    Note = Blank(o.Notes),
                    Quantity = o.Quantity,
                    Amount = r.ShowCost ? o.EstimatedUnitCost : null,
                    AmountLabel = r.ShowCost && o.EstimatedUnitCost.HasValue ? "Est. unit cost" : null,
                    Link = $"purchase-orders/{o.Id}",
                    Reference = o.OrderNumber,
                    By = o.CreatedBy == Guid.Empty ? null : o.CreatedBy.ToString()
                });
            }

            // ---- Batches added by hand (a delivery's batch is already the delivery event)
            var batches = await _unitOfWork.Query<MedicineBatch>()
                .Where(b => b.ProductId == r.ProductId && b.ReceivedDate >= since && b.ReceivedDate < until)
                .Select(b => new { b.BatchNumber, b.ReceivedDate, b.InitialQuantity, b.UnitCost, b.UnitSalePrice, b.ExpiryDate, b.IsActive })
                .ToListAsync(ct);
            foreach (var b in batches)
            {
                var fromDelivery = received.Any(d => d.ShipmentArrivalDate == b.ReceivedDate && d.ItemCount == b.InitialQuantity)
                    || b.BatchNumber.StartsWith("SHP-", StringComparison.Ordinal);
                if (fromDelivery) continue;
                events.Add(new ProductHistoryEventDto
                {
                    Kind = ProductHistoryKinds.Batch,
                    DateUtc = b.ReceivedDate,
                    Title = r.TracksExpiry ? "Batch added" : "Stock added",
                    Detail = Join(r.TracksExpiry ? $"Batch {b.BatchNumber}" : null,
                        !r.TracksExpiry ? null : b.ExpiryDate >= MedicineBatch.NoExpiry.AddDays(-1) ? "no expiry" : $"expires {b.ExpiryDate:yyyy-MM-dd}",
                        $"sells at {Money(b.UnitSalePrice)}"),
                    StockChange = b.InitialQuantity,
                    Amount = r.ShowCost ? b.UnitCost : null,
                    AmountLabel = r.ShowCost ? "Unit cost" : null,
                    Link = $"medicine-batches/{r.ProductId}",
                    Tag = b.IsActive ? null : "Removed"
                });
            }

            // ---- Edits (audit trail; AuditLog isn't tenant-scoped, so filter by tenant here)
            var key = r.ProductId.ToString(CultureInfo.InvariantCulture);
            var audits = await _unitOfWork.Query<AuditLog>()
                .Where(a => a.TenantId == r.TenantId && a.EntityType == nameof(Product) && a.EntityId == key
                            && a.TimestampUtc >= since && a.TimestampUtc < until)
                .Select(a => new { a.TimestampUtc, a.Action, a.Details, a.UserName, a.UserId, a.CorrelationId })
                .ToListAsync(ct);
            var parsed = new List<(DateTime When, string Action, List<(string Field, string? Old, string? New)> Changes, string? By)>();
            // Creating an item can save it twice in one request (e.g. the price is worked out after the insert):
            // that follow-up is part of "Item created", not an edit.
            var auditNames = audits.Where(a => a.UserId != null && a.UserName != null).GroupBy(a => a.UserId!)
                .ToDictionary(g => g.Key, g => g.First().UserName!);
            var createdIn = audits.Where(a => a.Action == "Created" && !string.IsNullOrEmpty(a.CorrelationId))
                .Select(a => a.CorrelationId!).ToHashSet();
            foreach (var a in audits)
            {
                if (a.Action != "Created" && a.CorrelationId != null && createdIn.Contains(a.CorrelationId)) continue;
                var changes = a.Action == "Created" ? new List<(string Field, string? Old, string? New)>() : ParseChanges(a.Details);
                if (a.Action != "Created")
                {
                    changes = changes.Where(c => !IgnoredFields.Contains(c.Field) && (r.ShowCost || !CostFields.Contains(c.Field))).ToList();
                    if (changes.Count == 0) continue;
                }
                parsed.Add((a.TimestampUtc, a.Action, changes, a.UserId ?? a.UserName));
                if (a.UserId != null) userIds.Add(a.UserId);
            }
            List<int> Mentioned(string field) => parsed.SelectMany(p => p.Changes).Where(c => c.Field == field)
                .SelectMany(c => new[] { c.Old, c.New }).Select(v => int.TryParse(v, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
            var recordNames = new Dictionary<string, Dictionary<int, string>>(); // what the ids in those edits stand for
            if (Mentioned("ProductCategoryId") is { Count: > 0 } categoryIds)
                recordNames["ProductCategoryId"] = await _unitOfWork.Query<ProductCategory>().Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name ?? "", ct);
            if (Mentioned("SupplierId").Count > 0) recordNames["SupplierId"] = UsualSuppliers.Names(_unitOfWork);
            foreach (var p in parsed)
            {
                var lines = p.Changes.Select(c => FormatChange(c.Field, c.Old, c.New, recordNames)).ToList();
                var priceChange = p.Changes.FirstOrDefault(c => c.Field == "CurrentSalePrice");
                events.Add(new ProductHistoryEventDto
                {
                    Kind = ProductHistoryKinds.Edit,
                    DateUtc = p.When,
                    Title = p.Action switch
                    {
                        "Created" => "Item created",
                        "Deactivated" => "Item deactivated",
                        "Reactivated" => "Item reactivated",
                        _ when p.Changes.Count == 1 && priceChange.Field != null => "Sale price changed",
                        _ => "Item edited"
                    },
                    Detail = p.Action == "Created" ? null : string.Join(" · ", lines.Take(2)) + (lines.Count > 2 ? $" · +{lines.Count - 2} more" : ""),
                    Changes = lines,
                    By = p.By
                });
            }

            // Names for the user ids collected above.
            if (userIds.Count > 0)
            {
                var ids = userIds.ToList();
                var names = (await _unitOfWork.Query<MercuriusUser>().Where(u => ids.Contains(u.Id))
                        .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToListAsync(ct))
                    .ToDictionary(u => u.Id, u => ($"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } n) ? n : u.Email);
                foreach (var e in events.Where(e => e.By != null))
                    e.By = names.GetValueOrDefault(e.By!)
                        ?? (e.Kind == ProductHistoryKinds.Edit ? auditNames.GetValueOrDefault(e.By!) ?? e.By : null);
                foreach (var e in events.Where(e => e.ApprovedBy != null)) e.ApprovedBy = names.GetValueOrDefault(e.ApprovedBy!);
            }

            var counts = ProductHistoryKinds.All.ToDictionary(k => k, k => events.Count(e => e.Kind == k));
            var matching = events.Where(e => r.Kinds.Count == 0 || r.Kinds.Contains(e.Kind))
                .Where(e => InRange(e.DateUtc))
                .OrderByDescending(e => e.DateUtc).ThenBy(e => Array.IndexOf(ProductHistoryKinds.All, e.Kind))
                .ToList();

            return new ProductHistoryDto
            {
                Counts = counts,
                Total = matching.Count,
                Events = matching.Skip(r.Skip).Take(r.Take).ToList()
            };
        }

        internal static decimal LineTotal(decimal quantity, decimal salePrice, decimal? customTotal) =>
            customTotal ?? salePrice * quantity;

        private static List<(string Field, string? Old, string? New)> ParseChanges(string? json)
        {
            var result = new List<(string Field, string? Old, string? New)>();
            if (string.IsNullOrWhiteSpace(json)) return result;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Object
                        && prop.Value.TryGetProperty("old", out var oldValue) && prop.Value.TryGetProperty("new", out var newValue))
                        result.Add((prop.Name, Text(oldValue), Text(newValue)));
                }
            }
            catch (JsonException)
            {
                // An old or clipped row: nothing to show.
            }
            return result;
        }

        private static string? Text(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => value.GetString(),
            _ => value.GetRawText()
        };

        private static string FormatChange(string field, string? oldValue, string? newValue, Dictionary<string, Dictionary<int, string>> names)
        {
            var label = FieldLabels.TryGetValue(field, out var l) ? l : SplitWords(field);
            string Show(string? v)
            {
                if (string.IsNullOrWhiteSpace(v)) return field == "SupplierId" ? "the category's" : "—";
                if (names.TryGetValue(field, out var known)) return int.TryParse(v, out var id) && known.TryGetValue(id, out var n) ? n : v;
                if (field == "IsActive") return v == "true" ? "Yes" : "No";
                if (field == "ImageFilename") return "photo";
                if (field.EndsWith("Price", StringComparison.Ordinal) && decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var money))
                    return Money(money);
                if (decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) && field != "ProductCode" && field != "Barcode")
                    return Qty(number);
                return v.Length > 60 ? v[..57] + "…" : v;
            }
            if (field == "ImageFilename") return string.IsNullOrWhiteSpace(newValue) ? "Photo removed" : "Photo changed";
            if (field is "Description" or "Note" or "CustomWarning") return $"{label} changed";
            return $"{label}: {Show(oldValue)} → {Show(newValue)}";
        }

        private static string SplitWords(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

        private static string? ChannelText(string? channel, string? device) => channel switch
        {
            null or "" => null,
            "Loyverse" => "Loyverse",
            "Wholesale" => "Wholesale",
            "Web" => "Web till",
            "MobileApp" => string.IsNullOrWhiteSpace(device) ? "Mobile app" : device,
            _ => string.IsNullOrWhiteSpace(device) ? channel : device
        };

        private static string? PurchaseOrderStatusText(string? status) => status switch
        {
            "PendingApproval" => "pending approval",
            "Approved" => "approved",
            "OrderSent" => "sent to supplier",
            "ReceivedComplete" => "received",
            "ReceivedIncomplete" => "partly received",
            "Cancelled" => "cancelled",
            _ => status
        };

        private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private static string? Join(params string?[] parts)
        {
            var text = string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
            return text.Length == 0 ? null : text;
        }

        private static string Qty(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture);
        private static string Money(decimal v) => v.ToString("#,0.00", CultureInfo.InvariantCulture);
    }
}
