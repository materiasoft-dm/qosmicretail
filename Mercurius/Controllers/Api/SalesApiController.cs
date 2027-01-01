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
using Mercurius.Shared.Configuration;
using Mercurius.Shared.GCash;
using Mercurius.Shared.Sales;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // Web checkout (the Sell page), including sales the page queued while offline. Batch pricing,
    // stock deduction and the zero-stock audit log go through SaleRecorder, shared with
    // SyncController.PushInvoices (the mobile app's equivalent); each sale is one transaction.
    [ApiController]
    [Route("api/sales")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.NEWSALE_CREATE)]
    public class SalesApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly SaleRecorder _saleRecorder;

        public SalesApiController(IUnitOfWork unitOfWork, SaleRecorder saleRecorder)
        {
            _unitOfWork = unitOfWork;
            _saleRecorder = saleRecorder;
        }

        [HttpGet("customers")]
        public ActionResult<List<CustomerOptionDto>> GetCustomers(string? search = null)
        {
            // Inactive customers are kept on record but not offered at checkout.
            var query = _unitOfWork.Query<Customer>().Where(c => c.IsActive);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                query = query.Where(c => (c.FirstName != null && c.FirstName.ToLower().Contains(s))
                    || (c.LastName != null && c.LastName.ToLower().Contains(s))
                    || (c.ContactNumber != null && c.ContactNumber.Contains(s)));
            }
            var items = query.OrderBy(c => c.FirstName).Take(50)
                .Select(c => new CustomerOptionDto { Id = c.Id, Name = ((c.FirstName ?? "") + " " + (c.LastName ?? "")).Trim() }).ToList();
            return Ok(items);
        }

        // The till's category filter. Anyone who can sell needs it; managing categories is Settings → Product Categories.
        [HttpGet("categories")]
        public ActionResult<List<Mercurius.Shared.Configuration.ProductCategoryDto>> GetCategories(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Ok(_unitOfWork.Query<ProductCategory>().Where(c => c.IsActive).OrderBy(c => c.Name)
                .Select(c => new Mercurius.Shared.Configuration.ProductCategoryDto { Id = c.Id, Name = c.Name ?? string.Empty, IsActive = true })
                .ToList());
        }

        // The discounts a cashier can apply. Anyone who can sell may use them; setting them up is Settings → Discounts.
        [HttpGet("discounts")]
        public ActionResult<List<DiscountOptionDto>> GetDiscounts(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Ok(ActiveDiscounts());
        }

        private List<DiscountOptionDto> ActiveDiscounts() =>
            _unitOfWork.Query<Discount>().Where(d => d.IsActive).OrderBy(d => d.Name)
                .Select(d => new DiscountOptionDto { Id = d.Id, Name = d.Name, IsPercentage = d.IsPercentage, Value = d.Value })
                .ToList();

        // The fee product and fee table, so the till can add the fee to a cash-in or cash-out by itself.
        [HttpGet("gcash")]
        public ActionResult<GCashTillDto> GetGCash(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var fee = _unitOfWork.Query<Product>().Where(p => p.IsActive && p.GCashKind == GCashItems.Fee)
                .OrderBy(p => p.Id).Select(p => new { p.Id, p.Name }).FirstOrDefault();
            return Ok(new GCashTillDto { FeeProductId = fee?.Id, FeeProductName = fee?.Name, Brackets = GCashLedger.Brackets(_unitOfWork) });
        }

        [HttpGet("offline-catalog")]
        public ActionResult<List<OfflineProductDto>> GetOfflineCatalog(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var items = _unitOfWork.Query<Product>()
                .Where(p => p.IsActive)
                .Select(p => new OfflineProductDto
                {
                    Id = p.Id,
                    ProductCode = p.ProductCode ?? string.Empty,
                    Barcode = p.Barcode,
                    Name = p.Name ?? string.Empty,
                    GenericName = p.GenericName,
                    BrandName = p.BrandName,
                    CategoryId = p.ProductCategoryId,
                    Category = p.ProductCategory != null ? p.ProductCategory.Name : null,
                    SupplierId = p.SupplierId ?? p.ProductCategory!.SupplierId,
                    Supplier = p.Supplier!.Name ?? p.ProductCategory!.Supplier!.Name,
                    SalePrice = p.CurrentSalePrice,
                    Stock = p.CurrentStock,
                    LowStockCount = p.LowStockCount,
                    GCashKind = p.GCashKind
                })
                .ToList();
            return Ok(items);
        }

        // Cashier's device saved this sale locally while offline (see Mercurius.Client's
        // OfflineSyncService) and is now replaying it. Idempotent by SyncId — matching
        // Api/SyncController.PushInvoices' contract for the mobile app — so a retried sync
        // (e.g. a flaky reconnect) never double-charges inventory for the same sale.
        [HttpPost("offline-sync")]
        public async Task<IActionResult> SyncOfflineSale(OfflineSaleRequest request, CancellationToken ct = default)
        {
            if (request.SyncId is not Guid syncId || syncId == Guid.Empty)
            {
                return BadRequest(new { error = "An offline sale needs its SyncId." });
            }
            var existing = await FindExistingSaleAsync(syncId, ct);
            if (existing != null) return Ok(existing);

            // The customer already paid the ticket's prices, so they're kept, same as a mobile sale.
            return await Mercurius.Services.ConcurrencyRetry.RunAsync(_unitOfWork,
                () => ProcessCheckoutAsync(request, syncId, request.CreatedAtUtc, keepTicketPrices: true, ct), ct);
        }

        // Idempotent by SyncId too: the Sell page picks one per sale, so a retry after a lost
        // response (or the same sale later replayed from the offline queue) returns the sale
        // already made instead of charging it twice.
        [HttpPost("checkout")]
        public async Task<IActionResult> Checkout(CheckoutRequest request, CancellationToken ct = default)
        {
            if (request.SyncId is Guid syncId && syncId != Guid.Empty)
            {
                var existing = await FindExistingSaleAsync(syncId, ct);
                if (existing != null) return Ok(existing);
                return await Mercurius.Services.ConcurrencyRetry.RunAsync(_unitOfWork,
                    () => ProcessCheckoutAsync(request, syncId, DateTime.UtcNow, keepTicketPrices: false, ct), ct);
            }
            var newSyncId = Guid.NewGuid();
            return await Mercurius.Services.ConcurrencyRetry.RunAsync(_unitOfWork,
                () => ProcessCheckoutAsync(request, newSyncId, DateTime.UtcNow, keepTicketPrices: false, ct), ct);
        }

        private async Task<CheckoutResultDto?> FindExistingSaleAsync(Guid syncId, CancellationToken ct)
        {
            var invoice = (await _unitOfWork.Repository<Invoice>().FindAsync(i => i.SyncId == syncId, ct)).FirstOrDefault();
            if (invoice == null) return null;
            var items = await _unitOfWork.Repository<InvoiceItem>().FindAsync(ii => ii.InvoiceId == invoice.Id, ct);
            var total = items.Sum(ii => ii.CustomTotalPrice ?? ii.SalePrice * ii.Quantity);
            var paidInCash = PaymentMethods.Normalize(invoice.PaymentMethod, invoice.Notes) == PaymentMethods.Cash;
            return new CheckoutResultDto
            {
                InvoiceNumber = invoice.InvoiceNumber,
                InvoiceId = invoice.Id,
                Total = total,
                Change = paidInCash ? invoice.PaidAmount - total : 0m
            };
        }

        // keepTicketPrices: charge what the ticket showed (an offline sale the customer already
        // paid). Otherwise the server's price is charged, and a ticket showing anything else is
        // turned back with the current prices before anything is saved.
        private async Task<IActionResult> ProcessCheckoutAsync(CheckoutRequest request, Guid syncId, DateTime invoiceDateUtc, bool keepTicketPrices, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (request.Items == null || request.Items.Count == 0)
            {
                return BadRequest(new { error = "Add at least one item before charging." });
            }
            if (request.Items.Any(i => i.Quantity <= 0))
            {
                return BadRequest(new { error = "Every item needs a quantity of at least 1." });
            }

            // Older saved sales and other clients send no discounts.
            var discounts = (request.Discounts ?? new()).Where(d => d.ProductIds is { Count: > 0 }).ToList();
            foreach (var d in discounts)
            {
                if (DiscountRules.Check(d.Name, d.IsPercentage, d.Value) is string discountError) return BadRequest(new { error = discountError });
            }
            if (discounts.SelectMany(d => d.ProductIds.Distinct()).GroupBy(id => id).Any(g => g.Count() > 1))
            {
                return BadRequest(new { error = "An item can only have one discount." });
            }

            Customer? customer = null;
            if (request.CustomerId > 0)
            {
                customer = (await _unitOfWork.Repository<Customer>().FindAsync(c => c.Id == request.CustomerId, ct)).FirstOrDefault();
                if (customer == null)
                {
                    // A sale replayed from a device's outbox was already paid for: record it without the
                    // customer (removed since) rather than refuse it, as the mobile sync does.
                    if (!keepTicketPrices) return BadRequest(new { error = "Selected customer not found." });
                    request.CustomerId = 0;
                }
            }

            var paymentMethod = PaymentMethods.Normalize(request.PaymentMethod);
            var isCash = paymentMethod == PaymentMethods.Cash;
            var paymentNote = paymentMethod switch
            {
                PaymentMethods.Card => "Paid by card",
                PaymentMethods.GCash => "Paid by GCash",
                _ => "Paid by cash"
            };
            var resolvedNotes = string.IsNullOrWhiteSpace(request.Notes) ? paymentNote : $"{request.Notes} ({paymentNote})";

            var productIds = request.Items.Select(i => i.ProductId).Distinct().ToList();
            var productMap = (await _unitOfWork.Repository<Product>().FindAsync(p => productIds.Contains(p.Id), ct)).ToDictionary(p => p.Id);
            if (productIds.Any(id => !productMap.ContainsKey(id)))
            {
                // Used to skip the line and save the rest, so the sale was recorded short of what
                // the customer paid for.
                return BadRequest(new { error = "An item on this ticket is no longer in the catalog. Remove it and try again." });
            }

            // Money handed over for GCash (or the other way round) is never discounted, and needs its amount.
            if (request.Items.Any(i => GCashItems.IsGCash(productMap[i.ProductId].GCashKind) && !(i.UnitPrice > 0)))
                return BadRequest(new { error = "Enter the amount of the GCash cash-in, cash-out or fee." });
            foreach (var d in discounts) d.ProductIds = d.ProductIds.Where(id => !productMap.TryGetValue(id, out var p) || !GCashItems.IsMoney(p.GCashKind)).ToList();
            discounts = discounts.Where(d => d.ProductIds.Count > 0).ToList();

            // Price every line before writing anything, so a stale ticket can be turned back cleanly.
            var lines = new List<(CartLineRequest Line, Product Product, SaleRecorder.LineQuote Quote, decimal Charged)>();
            foreach (var line in request.Items)
            {
                var product = productMap[line.ProductId];
                var quote = await _saleRecorder.QuoteAsync(_unitOfWork, product, line.Quantity, ct);
                if (GCashItems.IsGCash(product.GCashKind)) quote = quote with { SalePrice = line.UnitPrice!.Value };
                var charged = keepTicketPrices && line.UnitPrice is decimal paid ? paid : quote.SalePrice;
                lines.Add((line, product, quote, charged));
            }

            var stale = lines.Where(l => !keepTicketPrices && l.Line.UnitPrice is decimal shown && shown != l.Quote.SalePrice).ToList();

            // The same for discounts: one that was changed or switched off since the ticket was made.
            var discountIds = discounts.Select(d => d.DiscountId).ToList();
            var known = discountIds.Count == 0 ? new Dictionary<int, Discount>()
                : (await _unitOfWork.Repository<Discount>().FindAsync(d => discountIds.Contains(d.Id), ct)).ToDictionary(d => d.Id);
            var staleDiscounts = keepTicketPrices ? new List<SaleDiscountRequest>()
                : discounts.Where(d => !known.TryGetValue(d.DiscountId, out var now) || !now.IsActive
                    || now.IsPercentage != d.IsPercentage || now.Value != d.Value).ToList();
            if (stale.Count > 0 || staleDiscounts.Count > 0)
            {
                var names = string.Join(", ", stale.Select(l => l.Product.Name).Concat(staleDiscounts.Select(d => d.Name)));
                return Conflict(new CheckoutPriceChangeDto
                {
                    Error = stale.Count > 0
                        ? $"The price changed for {names}. The ticket has been updated; check the new total and charge again."
                        : $"The discount changed: {names}. The ticket has been updated; check the new total and charge again.",
                    Discounts = staleDiscounts.Count > 0 ? ActiveDiscounts() : null,
                    Prices = lines.Select(l => new CartLinePriceDto { ProductId = l.Product.Id, UnitPrice = l.Quote.SalePrice }).ToList()
                });
            }

            // What comes off each line, worked out exactly as the ticket did.
            var taken = new (decimal Amount, SaleDiscountRequest? Discount)[lines.Count];
            foreach (var d in discounts)
            {
                var index = Enumerable.Range(0, lines.Count).Where(i => d.ProductIds.Contains(lines[i].Product.Id)).ToList();
                var amounts = SaleDiscounts.Split(d.IsPercentage, d.Value, index.Select(i => lines[i].Charged * lines[i].Line.Quantity).ToList());
                for (var n = 0; n < index.Count; n++) taken[index[n]] = (amounts[n], d);
            }

            var locationId = await Mercurius.Services.CurrentLocation.GetIdAsync(_unitOfWork, User);
            var now = DateTime.UtcNow;
            var cashierId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : Guid.Empty;

            var invoice = new Invoice
            {
                SyncId = syncId,
                CustomerId = request.CustomerId > 0 ? request.CustomerId : (int?)null,
                LocationId = locationId,
                StatusId = (int)StatusCollection.InvoiceStatus.Completed,
                InvoiceDate = invoiceDateUtc,
                InvoiceNumber = SaleRecorder.NewInvoiceNumber(now, syncId),
                Notes = resolvedNotes,
                PaymentMethod = paymentMethod,
                PaidAmount = request.AmountReceived,
                CreatedDate = now,
                // Cashier + origin, shown on every mobile terminal's Receipts list (the Blazor app
                // is the web app, so it reports as Web too).
                CreatedBy = cashierId,
                SourceChannel = "Web"
            };
            var soldBy = new SaleRecorder.SoldBy(cashierId, User.Identity?.Name ?? "Unknown", "web");

            var grandTotal = 0m;
            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                await _unitOfWork.Repository<Invoice>().AddAsync(invoice, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                for (var i = 0; i < lines.Count; i++)
                {
                    var (line, product, quote, charged) = lines[i];
                    var item = await _saleRecorder.RecordLineAsync(_unitOfWork, invoice, product, line.Quantity, quote, charged, soldBy, ct: ct);
                    var lineTotal = charged * line.Quantity;
                    if (taken[i].Discount is { } discount)
                    {
                        lineTotal -= taken[i].Amount;
                        item.CustomTotalPrice = lineTotal;
                        item.DiscountName = SaleDiscounts.Label(discount.Name.Trim(), discount.IsPercentage, discount.Value);
                        item.DiscountId = known.ContainsKey(discount.DiscountId) ? discount.DiscountId : null;
                    }
                    grandTotal += lineTotal;
                }
                await _unitOfWork.SaveChangesAsync(ct);
                await _saleRecorder.RefreshPricesAsync(_unitOfWork, productIds, ct);
                await _unitOfWork.CommitTransactionAsync(ct);
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(ct);
                throw;
            }

            return Ok(new CheckoutResultDto
            {
                InvoiceNumber = invoice.InvoiceNumber,
                InvoiceId = invoice.Id,
                Total = grandTotal,
                Change = isCash ? request.AmountReceived - grandTotal : 0m
            });
        }
    }
}
