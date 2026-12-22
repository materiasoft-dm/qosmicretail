using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Invoices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // Invoices page, invoice details and refunds. Applies no IsActive/status exclusion — even
    // "Deleted"-status invoices still list; status is purely a display concern.
    // Route is "api/invoice-list", not "api/invoices": that route belonged to an older,
    // differently-shaped API, and an old client calling it should get a 404, not this shape.
    [ApiController]
    [Route("api/invoice-list")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.INVOICE_INDEX)]
    public class InvoicesApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly Mercurius.Services.AdjustmentService _adjustmentService;
        private readonly Mercurius.Services.BatchPricingService _batchPricingService;

        public InvoicesApiController(IUnitOfWork unitOfWork, Mercurius.Services.AdjustmentService adjustmentService,
            Mercurius.Services.BatchPricingService batchPricingService)
        {
            _unitOfWork = unitOfWork;
            _adjustmentService = adjustmentService;
            _batchPricingService = batchPricingService;
        }

        // sortBy: number | date (default) | due | status | paid.
        // from/to: calendar days (yyyy-MM-dd), both inclusive, in the viewer's time zone
        // (utcOffsetMinutes, e.g. 480 for Manila). Invoice dates are stored in UTC, so the range is
        // the viewer's days turned into UTC bounds — same as the dashboard's "today". Either may be
        // left out for an open-ended range.
        [HttpGet]
        public ActionResult<InvoiceListResultDto> Get(string? search = null, int page = 1, int pageSize = 25,
            string? sortBy = null, bool desc = true, DateTime? from = null, DateTime? to = null,
            int? utcOffsetMinutes = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 25;
            if (pageSize > 200) pageSize = 200;

            var query = _unitOfWork.Query<Invoice>();
            if (from.HasValue && to.HasValue && from.Value.Date > to.Value.Date)
                (from, to) = (to, from);
            var offset = TimeSpan.FromMinutes(Math.Clamp(
                utcOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes, -14 * 60, 14 * 60));
            if (from.HasValue)
            {
                var fromUtc = DateTime.SpecifyKind(from.Value.Date - offset, DateTimeKind.Utc);
                query = query.Where(i => i.InvoiceDate >= fromUtc);
            }
            if (to.HasValue)
            {
                var toUtcExclusive = DateTime.SpecifyKind(to.Value.Date.AddDays(1) - offset, DateTimeKind.Utc);
                query = query.Where(i => i.InvoiceDate < toUtcExclusive);
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                var matchingCustomerIds = _unitOfWork.Query<Customer>()
                    .Where(c => (c.FirstName != null && c.FirstName.ToLower().Contains(s))
                             || (c.LastName != null && c.LastName.ToLower().Contains(s)))
                    .Select(c => c.Id).ToList();

                // Invoice #, customer name, or the name/SKU of an item on it.
                var matchingProductIds = _unitOfWork.Query<Product>()
                    .Where(p => (p.Name != null && p.Name.ToLower().Contains(s))
                             || (p.ProductCode != null && p.ProductCode.ToLower().Contains(s)))
                    .Select(p => p.Id);
                var invoicesWithProduct = _unitOfWork.Query<InvoiceItem>()
                    .Where(ii => matchingProductIds.Contains(ii.ProductId))
                    .Select(ii => ii.InvoiceId);

                query = query.Where(i => (i.InvoiceNumber != null && i.InvoiceNumber.ToLower().Contains(s))
                                      || (i.CustomerId.HasValue && matchingCustomerIds.Contains(i.CustomerId.Value))
                                      || invoicesWithProduct.Contains(i.Id));
            }

            var total = query.Count();
            // SQLite can't ORDER BY a decimal column, so paid amount sorts as a double.
            IOrderedQueryable<Invoice> ordered = (sortBy ?? "date").ToLowerInvariant() switch
            {
                "number" => desc ? query.OrderByDescending(i => i.InvoiceNumber) : query.OrderBy(i => i.InvoiceNumber),
                "due" => desc ? query.OrderByDescending(i => i.InvoiceDueDate) : query.OrderBy(i => i.InvoiceDueDate),
                "status" => desc ? query.OrderByDescending(i => i.StatusId) : query.OrderBy(i => i.StatusId),
                "paid" => desc ? query.OrderByDescending(i => (double?)i.PaidAmount) : query.OrderBy(i => (double?)i.PaidAmount),
                _ => desc ? query.OrderByDescending(i => i.InvoiceDate) : query.OrderBy(i => i.InvoiceDate)
            };
            var pageItems = ordered.ThenByDescending(i => i.Id)
                .Skip((page - 1) * pageSize).Take(pageSize).ToList();

            var customerIds = pageItems.Where(i => i.CustomerId.HasValue).Select(i => i.CustomerId!.Value).Distinct().ToList();
            var customerLookup = customerIds.Count == 0
                ? new Dictionary<int, string>()
                : _unitOfWork.Query<Customer>().Where(c => customerIds.Contains(c.Id))
                    .ToDictionary(c => c.Id, c => $"{c.FirstName} {c.LastName}".Trim());

            // The page's lines with their product names, in two queries for the whole page.
            var pageIds = pageItems.Select(i => i.Id).ToList();
            var pageLines = pageIds.Count == 0 ? new List<InvoiceItem>()
                : _unitOfWork.Query<InvoiceItem>().Where(ii => pageIds.Contains(ii.InvoiceId)).OrderBy(ii => ii.Id).ToList();
            var lineProductIds = pageLines.Select(l => l.ProductId).Distinct().ToList();
            var productNames = lineProductIds.Count == 0 ? new Dictionary<int, string>()
                : _unitOfWork.Query<Product>().Where(p => lineProductIds.Contains(p.Id))
                    .ToDictionary(p => p.Id, p => p.Name ?? string.Empty);
            var linesByInvoice = pageLines.ToLookup(l => l.InvoiceId);

            var items = pageItems.Select(i =>
            {
                string customerName = string.Empty;
                if (i.CustomerId.HasValue) customerLookup.TryGetValue(i.CustomerId.Value, out customerName!);
                var statusName = Enum.IsDefined(typeof(StatusCollection.InvoiceStatus), i.StatusId)
                    ? ((StatusCollection.InvoiceStatus)i.StatusId).ToString()
                    : "Unknown";
                return new InvoiceListItemDto
                {
                    Id = i.Id,
                    InvoiceNumber = i.InvoiceNumber ?? string.Empty,
                    InvoiceDate = i.InvoiceDate,
                    InvoiceDueDate = i.InvoiceDueDate,
                    CustomerName = customerName ?? string.Empty,
                    StatusId = i.StatusId,
                    StatusName = statusName,
                    PaidAmount = i.PaidAmount,
                    TotalAmount = linesByInvoice[i.Id].Sum(l => l.CustomTotalPrice ?? l.SalePrice * l.Quantity),
                    HasRefund = i.HasRefund,
                    Lines = linesByInvoice[i.Id].Select(l => new InvoiceListLineDto
                    {
                        ProductName = productNames.TryGetValue(l.ProductId, out var name) ? name : string.Empty,
                        Quantity = l.Quantity
                    }).ToList()
                };
            }).ToList();

            return Ok(new InvoiceListResultDto { Items = items, Total = total });
        }

        // The Refunds page: every refund in the tenant, newest first, searchable by refund # or
        // invoice #. One query per lookup table for the whole page (no N+1 per refund).
        // sortBy: number | invoice | date (default).
        [HttpGet("refunds")]
        public ActionResult<RefundListResultDto> GetRefunds(string? search = null, int page = 1, int pageSize = 25,
            string? sortBy = null, bool desc = true, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 25;
            if (pageSize > 200) pageSize = 200;

            // An inactive refund was cancelled (e.g. in Loyverse) and has no lines left: not a refund any more.
            var query = _unitOfWork.Query<InvoiceRefund>().Where(r => r.IsActive);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                var matchingInvoiceIds = _unitOfWork.Query<Invoice>()
                    .Where(i => i.InvoiceNumber != null && i.InvoiceNumber.ToLower().Contains(s))
                    .Select(i => i.Id).ToList();
                query = query.Where(r => (r.RefundNumber != null && r.RefundNumber.ToLower().Contains(s))
                                         || matchingInvoiceIds.Contains(r.InvoiceId));
            }

            var total = query.Count();
            IOrderedQueryable<InvoiceRefund> ordered = (sortBy ?? "date").ToLowerInvariant() switch
            {
                "number" => desc ? query.OrderByDescending(r => r.RefundNumber) : query.OrderBy(r => r.RefundNumber),
                "invoice" => desc ? query.OrderByDescending(r => r.InvoiceId) : query.OrderBy(r => r.InvoiceId),
                _ => desc ? query.OrderByDescending(r => r.DateRefunded) : query.OrderBy(r => r.DateRefunded)
            };
            var refunds = ordered.ThenByDescending(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize).ToList();

            var refundIds = refunds.Select(r => r.Id).ToList();
            var lines = refundIds.Count == 0 ? new List<InvoiceItemRefund>()
                : _unitOfWork.Query<InvoiceItemRefund>().Where(l => refundIds.Contains(l.InvoiceRefundId)).ToList();

            var invoiceIds = refunds.Select(r => r.InvoiceId).Distinct().ToList();
            var invoices = invoiceIds.Count == 0 ? new Dictionary<int, Invoice>()
                : _unitOfWork.Query<Invoice>().Where(i => invoiceIds.Contains(i.Id)).ToDictionary(i => i.Id);

            var customerIds = invoices.Values.Where(i => i.CustomerId.HasValue).Select(i => i.CustomerId!.Value).Distinct().ToList();
            var customers = customerIds.Count == 0 ? new Dictionary<int, string>()
                : _unitOfWork.Query<Customer>().Where(c => customerIds.Contains(c.Id))
                    .ToDictionary(c => c.Id, c => $"{c.FirstName} {c.LastName}".Trim());

            var itemIds = lines.Select(l => l.InvoiceItemId).Distinct().ToList();
            var invoiceItems = itemIds.Count == 0 ? new Dictionary<int, InvoiceItem>()
                : _unitOfWork.Query<InvoiceItem>().Where(ii => itemIds.Contains(ii.Id)).ToDictionary(ii => ii.Id);

            var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
            var products = productIds.Count == 0 ? new Dictionary<int, string>()
                : _unitOfWork.Query<Product>().Where(p => productIds.Contains(p.Id)).ToDictionary(p => p.Id, p => p.Name ?? string.Empty);

            var reasonIds = lines.Select(l => l.RefundReasonId).Distinct().ToList();
            var reasons = reasonIds.Count == 0 ? new Dictionary<int, string>()
                : _unitOfWork.Query<RefundReason>().Where(r => reasonIds.Contains(r.Id)).ToDictionary(r => r.Id, r => r.Name ?? string.Empty);

            // Users aren't tenant-filtered, but these ids come from this tenant's refunds only.
            var userIds = refunds.Where(r => r.RefundedByUserId != Guid.Empty).Select(r => r.RefundedByUserId.ToString()).Distinct().ToList();
            var users = userIds.Count == 0 ? new Dictionary<string, string>()
                : _unitOfWork.Query<Mercurius.Repo.IdentityModel.MercuriusUser>().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToList()
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace($"{u.FirstName} {u.LastName}".Trim())
                        ? u.Email ?? string.Empty : $"{u.FirstName} {u.LastName}".Trim(), StringComparer.OrdinalIgnoreCase);

            var items = refunds.Select(r =>
            {
                var refundLines = lines.Where(l => l.InvoiceRefundId == r.Id).ToList();
                invoices.TryGetValue(r.InvoiceId, out var invoice);
                var customerName = invoice?.CustomerId is int cid && customers.TryGetValue(cid, out var c) ? c : string.Empty;
                var productNames = refundLines.Select(l => products.TryGetValue(l.ProductId, out var n) ? n : "(deleted product)")
                    .Distinct().ToList();
                users.TryGetValue(r.RefundedByUserId.ToString(), out var refundedBy);
                return new RefundListItemDto
                {
                    Id = r.Id,
                    RefundNumber = r.RefundNumber ?? string.Empty,
                    DateRefunded = r.DateRefunded,
                    InvoiceId = r.InvoiceId,
                    InvoiceNumber = invoice?.InvoiceNumber ?? string.Empty,
                    CustomerName = customerName,
                    Products = productNames.Count switch
                    {
                        0 => string.Empty,
                        1 => productNames[0],
                        _ => $"{productNames[0]} +{productNames.Count - 1} more"
                    },
                    LineCount = refundLines.Count,
                    Quantity = refundLines.Sum(l => l.Quantity),
                    Amount = refundLines.Sum(l => invoiceItems.TryGetValue(l.InvoiceItemId, out var ii) ? UnitPrice(ii) * l.Quantity : 0m),
                    Reasons = string.Join(", ", refundLines.Select(l => reasons.TryGetValue(l.RefundReasonId, out var n) ? n : "(deleted reason)").Distinct()),
                    RestockedLines = refundLines.Count(l => l.WasRestocked),
                    RefundedBy = refundedBy ?? string.Empty,
                    Notes = r.Notes
                };
            }).ToList();

            return Ok(new RefundListResultDto { Items = items, Total = total });
        }

        // What one unit actually sold for: a custom line total (a negotiated price) wins over the
        // list sale price — the same rule the receipts use.
        private static decimal UnitPrice(InvoiceItem item) =>
            item.CustomTotalPrice.HasValue && item.Quantity != 0 ? item.CustomTotalPrice.Value / item.Quantity : item.SalePrice;

        // How the sale was paid, for display. Loyverse imports keep the tender's own name (GCASH,
        // Maya...) in the notes, since PaymentMethod only knows Cash/Card; wholesale orders have none.
        private static string? PaymentLabel(Invoice invoice)
        {
            if (invoice.SourceChannel == "Wholesale") return null;
            if (invoice.SourceChannel == "Loyverse" && invoice.Notes != null)
            {
                var m = System.Text.RegularExpressions.Regex.Match(invoice.Notes, @"Paid by ([^.]+)\.");
                if (m.Success) return m.Groups[1].Value.Trim();
            }
            return Mercurius.Services.PaymentMethods.Normalize(invoice.PaymentMethod, invoice.Notes);
        }

        // Refund reasons and refund headers are resolved in one batch each (no N+1 per line).
        [HttpGet("{id}")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.INVOICE_VIEW)]
        public async Task<ActionResult<InvoiceDetailDto>> GetDetail(int id, CancellationToken ct = default)
        {
            var invoice = await _unitOfWork.Repository<Invoice>().GetByIdAsync(id, ct);
            if (invoice == null) return NotFound();

            string customerName = string.Empty;
            if (invoice.CustomerId.HasValue)
            {
                var customer = await _unitOfWork.Repository<Customer>().GetByIdAsync(invoice.CustomerId.Value, ct);
                customerName = customer == null ? string.Empty : $"{customer.FirstName} {customer.LastName}".Trim();
            }
            var statusName = Enum.IsDefined(typeof(StatusCollection.InvoiceStatus), invoice.StatusId)
                ? ((StatusCollection.InvoiceStatus)invoice.StatusId).ToString() : "Unknown";

            var items = (await _unitOfWork.Repository<InvoiceItem>().FindAsync(ii => ii.InvoiceId == id, ct)).ToList();
            var productIds = items.Select(ii => ii.ProductId).Distinct().ToList();
            var productsById = (await _unitOfWork.Repository<Product>().FindAsync(p => productIds.Contains(p.Id), ct)).ToDictionary(p => p.Id);

            var itemIds = items.Select(ii => ii.Id).ToList();
            var refundLines = itemIds.Count == 0 ? new List<InvoiceItemRefund>() : (await _unitOfWork.Repository<InvoiceItemRefund>().FindAsync(r => itemIds.Contains(r.InvoiceItemId), ct)).ToList();
            var refundedQtyByItemId = refundLines.GroupBy(r => r.InvoiceItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));

            var itemRows = items.Select(ii =>
            {
                productsById.TryGetValue(ii.ProductId, out var product);
                refundedQtyByItemId.TryGetValue(ii.Id, out var refundedQty);
                return new InvoiceItemRowDto
                {
                    InvoiceItemId = ii.Id,
                    GCashKind = product?.GCashKind,
                    ProductName = product?.Name ?? "(deleted product)",
                    ProductCode = product?.ProductCode ?? string.Empty,
                    QuantitySold = ii.Quantity,
                    QuantityRefunded = refundedQty,
                    SalePrice = ii.SalePrice,
                    UnitPrice = UnitPrice(ii),
                    LineTotal = ii.CustomTotalPrice ?? ii.SalePrice * ii.Quantity,
                    DiscountName = ii.DiscountName
                };
            }).ToList();
            var itemsById = items.ToDictionary(ii => ii.Id);

            var reasonIds = refundLines.Select(r => r.RefundReasonId).Distinct().ToList();
            var reasonsById = reasonIds.Count == 0 ? new Dictionary<int, RefundReason>() : (await _unitOfWork.Repository<RefundReason>().FindAsync(r => reasonIds.Contains(r.Id), ct)).ToDictionary(r => r.Id);
            var refundHeaderIds = refundLines.Select(r => r.InvoiceRefundId).Distinct().ToList();
            var refundHeadersById = refundHeaderIds.Count == 0 ? new Dictionary<int, InvoiceRefund>() : (await _unitOfWork.Repository<InvoiceRefund>().FindAsync(r => refundHeaderIds.Contains(r.Id), ct)).ToDictionary(r => r.Id);

            // Cashier and refunders resolved in one query. Users aren't tenant-filtered, but these ids
            // come from this tenant's invoice and refunds only.
            var userIds = refundHeadersById.Values.Select(h => h.RefundedByUserId).Append(invoice.CreatedBy)
                .Where(g => g != Guid.Empty).Select(g => g.ToString()).Distinct().ToList();
            var userNames = userIds.Count == 0 ? new Dictionary<string, string>()
                : _unitOfWork.Query<Mercurius.Repo.IdentityModel.MercuriusUser>().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToList()
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace($"{u.FirstName} {u.LastName}".Trim())
                        ? u.Email ?? string.Empty : $"{u.FirstName} {u.LastName}".Trim(), StringComparer.OrdinalIgnoreCase);

            var refundHistory = refundLines.OrderByDescending(r => r.DateRefunded).Select(r =>
            {
                productsById.TryGetValue(r.ProductId, out var product);
                reasonsById.TryGetValue(r.RefundReasonId, out var reason);
                refundHeadersById.TryGetValue(r.InvoiceRefundId, out var header);
                itemsById.TryGetValue(r.InvoiceItemId, out var line);
                string? refundedBy = null;
                if (header != null) userNames.TryGetValue(header.RefundedByUserId.ToString(), out refundedBy);
                return new RefundHistoryRowDto
                {
                    RefundNumber = header?.RefundNumber ?? string.Empty,
                    DateRefunded = r.DateRefunded,
                    ProductName = product?.Name ?? "(deleted product)",
                    Quantity = r.Quantity,
                    ReasonName = reason?.Name ?? "(deleted reason)",
                    Remarks = r.Remarks,
                    WasRestocked = r.WasRestocked,
                    Amount = line == null ? 0m : UnitPrice(line) * r.Quantity,
                    RefundedBy = refundedBy ?? string.Empty
                };
            }).ToList();

            var locationName = _unitOfWork.Query<Location>().Where(l => l.Id == invoice.LocationId).Select(l => l.Name).FirstOrDefault();
            var (locationAddress, locationPhone) = await CurrentUserProfileService.BranchContactAsync(_unitOfWork, invoice.LocationId, ct);
            userNames.TryGetValue(invoice.CreatedBy.ToString(), out var cashierName);
            var isLoyverse = invoice.SourceChannel == "Loyverse";

            var activeReasons = (await _unitOfWork.Repository<RefundReason>().FindAsync(r => r.IsActive, ct))
                .OrderBy(r => r.Name)
                .Select(r => new RefundReasonOptionDto { Id = r.Id, Name = r.Name ?? string.Empty })
                .ToList();

            return Ok(new InvoiceDetailDto
            {
                Id = invoice.Id,
                InvoiceNumber = invoice.InvoiceNumber ?? string.Empty,
                InvoiceDate = invoice.InvoiceDate,
                CustomerName = customerName,
                StatusName = statusName,
                PaidAmount = invoice.PaidAmount,
                PaymentMethod = PaymentLabel(invoice),
                SourceChannel = invoice.SourceChannel,
                SourceDeviceName = invoice.SourceDeviceName,
                LocationName = locationName,
                LocationAddress = locationAddress,
                LocationPhone = locationPhone,
                // A Loyverse import's CreatedBy is whoever ran the sync, not who rang the sale up.
                CashierName = isLoyverse ? null : cashierName,
                Notes = invoice.Notes,
                Subtotal = itemRows.Sum(r => r.SalePrice * r.QuantitySold),
                Total = itemRows.Sum(r => r.LineTotal),
                RefundedAmount = refundHistory.Sum(r => r.Amount),
                Items = itemRows,
                RefundHistory = refundHistory,
                ActiveRefundReasons = activeReasons
            });
        }

        // Never trusts a client-computed max refundable quantity; the "Refund" AdjustmentReason is
        // looked up or created on demand; the invoice flips to Refunded only once every line is
        // fully refunded. One transaction, so a failure part-way can't leave a refund number with
        // no refunded line, or a refund recorded without its restock.
        [HttpPost("refund")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.REFUND_CREATE)]
        public Task<IActionResult> CreateRefund(CreateRefundRequest request, CancellationToken ct = default) =>
            Mercurius.Services.ConcurrencyRetry.RunAsync(_unitOfWork, () => CreateRefundAsync(request, ct), ct);

        private async Task<IActionResult> CreateRefundAsync(CreateRefundRequest request, CancellationToken ct)
        {
            var item = await _unitOfWork.Repository<InvoiceItem>().GetByIdAsync(request.InvoiceItemId, ct);
            if (item == null) return NotFound(new { error = "Invoice item not found." });

            var reason = await _unitOfWork.Repository<RefundReason>().GetByIdAsync(request.RefundReasonId, ct);
            if (reason == null || !reason.IsActive) return BadRequest(new { error = "Select a valid refund reason." });

            var existingRefunds = await _unitOfWork.Repository<InvoiceItemRefund>().FindAsync(r => r.InvoiceItemId == request.InvoiceItemId, ct);
            var alreadyRefunded = existingRefunds.Sum(r => r.Quantity);
            var remaining = item.Quantity - alreadyRefunded;
            if (request.Quantity <= 0 || request.Quantity > remaining)
            {
                return BadRequest(new { error = $"Quantity must be greater than 0 and no more than {remaining:0.##}." });
            }

            var invoice = await _unitOfWork.Repository<Invoice>().GetByIdAsync(item.InvoiceId, ct);
            if (invoice == null) return NotFound(new { error = "Invoice not found." });
            if (invoice.StatusId == (int)StatusCollection.InvoiceStatus.Deleted)
                return BadRequest(new { error = "This sale was cancelled, so there is nothing to refund." });

            await RecordRefundAsync(invoice, new[] { (item, request.Quantity) }, request.RefundReasonId, request.Notes, request.Restock, ct);
            return Ok(new { success = true });
        }

        // "Refund whole sale": everything still unrefunded on the invoice, as one refund (one REF number)
        // with one reason. The client sends the quantities it showed on the confirmation, so a request
        // that was queued offline, or that raced another refund, can never refund more than the person
        // agreed to: if any line no longer has that much left, nothing is refunded (409) and the page reloads.
        [HttpPost("{id:int}/refund-all")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.REFUND_CREATE)]
        public Task<IActionResult> RefundWholeInvoice(int id, RefundWholeInvoiceRequest request, CancellationToken ct = default) =>
            Mercurius.Services.ConcurrencyRetry.RunAsync(_unitOfWork, () => RefundWholeInvoiceAsync(id, request, ct), ct);

        private async Task<IActionResult> RefundWholeInvoiceAsync(int id, RefundWholeInvoiceRequest request, CancellationToken ct)
        {
            var invoice = await _unitOfWork.Repository<Invoice>().GetByIdAsync(id, ct);
            if (invoice == null) return NotFound(new { error = "Invoice not found." });
            if (invoice.StatusId == (int)StatusCollection.InvoiceStatus.Deleted)
                return BadRequest(new { error = "This sale was cancelled, so there is nothing to refund." });

            var reason = await _unitOfWork.Repository<RefundReason>().GetByIdAsync(request.RefundReasonId, ct);
            if (reason == null || !reason.IsActive) return BadRequest(new { error = "Select a valid refund reason." });

            var items = (await _unitOfWork.Repository<InvoiceItem>().FindAsync(ii => ii.InvoiceId == invoice.Id, ct)).ToList();
            var itemIds = items.Select(ii => ii.Id).ToList();
            var refunded = (await _unitOfWork.Repository<InvoiceItemRefund>().FindAsync(r => itemIds.Contains(r.InvoiceItemId), ct))
                .GroupBy(r => r.InvoiceItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
            decimal Left(InvoiceItem ii) => ii.Quantity - refunded.GetValueOrDefault(ii.Id);

            var toRefund = items.Where(ii => Left(ii) > 0).ToList();
            if (toRefund.Count == 0)
                return BadRequest(new { error = "This sale has already been fully refunded." });

            // What the person confirmed must be exactly what is left now, line for line.
            var expected = (request.Lines ?? new()).GroupBy(l => l.InvoiceItemId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
            var matches = expected.Count == toRefund.Count
                && toRefund.All(ii => expected.TryGetValue(ii.Id, out var q) && q == Left(ii));
            if (!matches)
                return Conflict(new { error = "This sale changed since you opened it (another refund was made). Check it again and retry." });

            await RecordRefundAsync(invoice, toRefund.Select(ii => (ii, Left(ii))).ToList(), request.RefundReasonId, request.Notes, request.Restock, ct);
            return Ok(new { success = true });
        }

        // One refund header with a line per (item, quantity), restocking each line onto the batch it was sold
        // from, then the invoice's status re-derived. One transaction, so a failure part-way can't leave a
        // refund number with no refunded line, or a refund recorded without its restock. Callers validate.
        private async Task RecordRefundAsync(Invoice invoice, IReadOnlyList<(InvoiceItem Item, decimal Quantity)> lines,
            int refundReasonId, string? notes, bool restock, CancellationToken ct)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var currentUserId = Guid.TryParse(userId, out var uid) ? uid : Guid.Empty;
            var now = DateTime.UtcNow;

            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                var refundHeader = new InvoiceRefund
                {
                    RefundNumber = $"REF-{now:yyyyMMddHHmmssfff}",
                    DateRefunded = now,
                    RefundedByUserId = currentUserId,
                    InvoiceId = invoice.Id,
                    CreatedDate = now,
                    CreatedBy = currentUserId,
                    Notes = notes ?? string.Empty,
                    IsActive = true
                };
                var refundedProducts = lines.Select(l => l.Item.ProductId).ToList();
                var gcashItems = _unitOfWork.Query<Product>().Where(p => refundedProducts.Contains(p.Id) && p.GCashKind > 0).Select(p => p.Id).ToHashSet();
                await _unitOfWork.Repository<InvoiceRefund>().AddAsync(refundHeader, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                AdjustmentReason? refundStockReason = null;
                foreach (var (item, quantity) in lines)
                {
                    var refundLine = new InvoiceItemRefund
                    {
                        InvoiceItemId = item.Id,
                        InvoiceId = invoice.Id,
                        ProductId = item.ProductId,
                        DateRefunded = now,
                        Quantity = quantity,
                        Remarks = notes,
                        InvoiceRefundId = refundHeader.Id,
                        RefundReasonId = refundReasonId,
                        WasRestocked = restock && !gcashItems.Contains(item.ProductId)
                    };
                    await _unitOfWork.Repository<InvoiceItemRefund>().AddAsync(refundLine, ct);
                    await _unitOfWork.SaveChangesAsync(ct);

                    // Nothing to put back on the shelf for a cash-in, cash-out or fee.
                    if (restock && !gcashItems.Contains(item.ProductId))
                    {
                        refundStockReason ??= await GetOrCreateRefundAdjustmentReasonAsync(ct);
                        var adjustment = new Adjustment
                        {
                            AdjustmentDate = now,
                            ReasonId = refundStockReason.Id,
                            Quantity = quantity,
                            ProductId = item.ProductId,
                            LocationId = invoice.LocationId,
                            Note = $"Restocked from refund {refundHeader.RefundNumber}",
                            CreatedBy = currentUserId,
                            CreatedDate = now,
                            IsActive = true,
                            InvoiceItemRefundId = refundLine.Id
                        };
                        await _unitOfWork.Repository<Adjustment>().AddAsync(adjustment, ct);
                        await _unitOfWork.SaveChangesAsync(ct);
                        await _adjustmentService.ApplyAsync(adjustment, ct);

                        // Back onto the batch the line was sold from, too. Otherwise the batches add up to
                        // less than the stock on the shelf and FIFO pricing moves on to newer stock early.
                        if (item.MedicineBatchId is int batchId
                            && await _unitOfWork.Repository<MedicineBatch>().GetByIdAsync(batchId, ct) is MedicineBatch batch)
                        {
                            batch.RemainingQuantity += quantity;
                            await _unitOfWork.Repository<MedicineBatch>().UpdateAsync(batch, ct);
                            await _unitOfWork.SaveChangesAsync(ct);
                            await _batchPricingService.RefreshActivePriceAsync(_unitOfWork, item.ProductId, ct);
                        }
                    }
                }

                invoice.HasRefund = true;
                var allItems = await _unitOfWork.Repository<InvoiceItem>().FindAsync(ii => ii.InvoiceId == invoice.Id, ct);
                var allItemIds = allItems.Select(ii => ii.Id).ToList();
                var allRefundLines = await _unitOfWork.Repository<InvoiceItemRefund>().FindAsync(r => allItemIds.Contains(r.InvoiceItemId), ct);
                var refundedByItemId = allRefundLines.GroupBy(r => r.InvoiceItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
                var fullyRefunded = allItems.All(ii => refundedByItemId.TryGetValue(ii.Id, out var qty) && qty >= ii.Quantity);
                if (fullyRefunded)
                {
                    invoice.StatusId = (int)StatusCollection.InvoiceStatus.Refunded;
                }
                else if (string.Equals(invoice.SourceChannel, "Wholesale", StringComparison.Ordinal))
                {
                    // A wholesale order's status says how it stands on payment (Paid / Partially paid /
                    // Unpaid). A refund lowers what's owed, so re-derive it from what's still due:
                    // otherwise an order left with nothing to pay still read "Partially paid".
                    var due = allItems.Sum(ii =>
                    {
                        var unit = ii.CustomTotalPrice.HasValue && ii.Quantity != 0 ? ii.CustomTotalPrice.Value / ii.Quantity : ii.SalePrice;
                        return unit * (ii.Quantity - (refundedByItemId.TryGetValue(ii.Id, out var refundedQty) ? refundedQty : 0m));
                    });
                    invoice.StatusId = (int)(invoice.PaidAmount >= due ? StatusCollection.InvoiceStatus.Completed
                        : invoice.PaidAmount > 0 ? StatusCollection.InvoiceStatus.PartiallyPaid
                        : StatusCollection.InvoiceStatus.DeferredPayment);
                }

                await _unitOfWork.Repository<Invoice>().UpdateAsync(invoice, ct);
                await _unitOfWork.SaveChangesAsync(ct);
                await _unitOfWork.CommitTransactionAsync(ct);
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }
        }

        private async Task<AdjustmentReason> GetOrCreateRefundAdjustmentReasonAsync(CancellationToken ct)
        {
            var existing = await _unitOfWork.Repository<AdjustmentReason>().FindAsync(r => r.Name == "Refund", ct);
            var found = existing.FirstOrDefault();
            if (found != null) return found;

            var created = new AdjustmentReason { Name = "Refund", Description = "Stock restored from a customer refund.", IsActive = true, IsInbound = true };
            await _unitOfWork.Repository<AdjustmentReason>().AddAsync(created, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return created;
        }
    }
}
