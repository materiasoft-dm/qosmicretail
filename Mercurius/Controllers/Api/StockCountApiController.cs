using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Adjustments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Monthly stock count (Inventory → Monthly Stock Count), one sheet per month:
    ///   Draft     — staff (STOCK_COUNT) search items and enter what is on the shelf; each count is saved
    ///               as entered, so they can stop and come back. Entering an item again replaces it.
    ///   Submitted — someone with STOCK_COUNT finalizes it. No more changes.
    ///   Approved  — a user with STOCK_COUNT_APPROVE (e.g. a "Store Owner" role) approves it, and only
    ///               then is each difference applied to stock as an adjustment, "Monthly stock count" (more
    ///               found) or "Monthly stock count (decrease)" (missing), through AdjustmentService.
    ///               Or they send it back to Draft with a note.
    /// Staff count blind: system stock and differences are only returned to approvers (or once approved).
    ///
    /// Offline: saving and removing a count are in OfflineWriteHandler.Allowed (each sets the item's count
    /// to a value, so a resend changes nothing). Submit, approve and send back are online only.
    /// </summary>
    [ApiController]
    [Route("api/stock-count")]
    [Authorize]
    public class StockCountApiController : ControllerBase
    {
        public const string MoreReason = "Monthly stock count";
        public const string LessReason = "Monthly stock count (decrease)";

        private readonly IUnitOfWork _unitOfWork;
        private readonly Mercurius.Services.AdjustmentService _adjustmentService;

        public StockCountApiController(IUnitOfWork unitOfWork, Mercurius.Services.AdjustmentService adjustmentService)
        {
            _unitOfWork = unitOfWork;
            _adjustmentService = adjustmentService;
        }

        private bool Can(string page) => User.HasClaim(MercuriusClaimTypes.AccessPages, page);
        private bool CanView => Can(P.STOCK_COUNT) || Can(P.STOCK_COUNT_APPROVE);
        private bool CanApprove => Can(P.STOCK_COUNT_APPROVE);

        internal static bool IsPeriod(string? period) =>
            period is { Length: 7 } && DateTime.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        private static string MonthName(string period) =>
            DateTime.ParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        private Guid UserId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

        private StockCountSheet? FindSheet(string period) =>
            _unitOfWork.Query<StockCountSheet>().FirstOrDefault(s => s.Period == period);

        // filter: uncounted (default) | counted | mismatch (approvers) | all. Search: name, SKU, barcode or category.
        // code: a scanned barcode or SKU, matched exactly.
        [HttpGet]
        public ActionResult<StockCountPageDto> Get(string period, string? search = null, string? code = null, string? filter = null,
            int page = 1, int pageSize = 30, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (!CanView) return Forbid();
            if (!IsPeriod(period)) return BadRequest(new { error = "Pick a month." });
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 30;
            if (pageSize > 200) pageSize = 200;

            var sheet = FindSheet(period);
            var showDiffs = CanApprove || sheet?.Status == StockCountSheet.Approved;
            var sheetId = sheet?.Id ?? -1;
            var lines = _unitOfWork.Query<StockCount>().Where(c => c.SheetId == sheetId);
            var products = _unitOfWork.Query<Product>().Where(p => p.IsActive && (p.GCashKind == null || p.GCashKind == 0)); // GCash items have no stock

            var activeIds = products.Select(p => p.Id).ToHashSet();
            var allLines = lines.Select(c => new { c.ProductId, c.Difference }).ToList()
                .Where(l => activeIds.Contains(l.ProductId)).ToList();

            var query = products;
            if (!string.IsNullOrWhiteSpace(code))
            {
                query = query.WithCode(code);
            }
            else if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                query = query.Where(p => (p.Name != null && p.Name.ToLower().Contains(s)) ||
                    (p.ProductCode != null && p.ProductCode.ToLower().Contains(s)) ||
                    (p.Barcode != null && p.Barcode.ToLower().Contains(s)) ||
                    (p.ProductCategory != null && p.ProductCategory.Name != null && p.ProductCategory.Name.ToLower().Contains(s)));
            }
            query = (filter ?? "uncounted").ToLowerInvariant() switch
            {
                "counted" => query.Where(p => lines.Any(c => c.ProductId == p.Id)),
                // SQLite stores decimals as text, so the comparison goes through double.
                "mismatch" when showDiffs => query.Where(p => lines.Any(c => c.ProductId == p.Id && (double)c.Difference != 0)),
                "all" => query,
                _ => query.Where(p => !lines.Any(c => c.ProductId == p.Id))
            };

            var total = query.Count();
            var pageItems = query.OrderBy(p => p.Name).ThenBy(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize)
                .Select(p => new { p.Id, p.Name, p.ProductCode, p.Barcode, Category = p.ProductCategory != null ? p.ProductCategory.Name : null })
                .ToList();

            var ids = pageItems.Select(p => p.Id).ToList();
            var pageLines = lines.Where(c => ids.Contains(c.ProductId)).ToList().ToDictionary(c => c.ProductId);
            var names = UserNames(pageLines.Values.Select(c => c.CountedBy)
                .Concat(new[] { sheet?.SubmittedBy, sheet?.ReviewedBy }.Where(g => g.HasValue).Select(g => g!.Value)));

            return Ok(new StockCountPageDto
            {
                Period = period,
                Status = sheet?.Status ?? StockCountStatus.NotStarted,
                SubmittedAt = sheet?.SubmittedAt,
                SubmittedBy = sheet?.SubmittedBy is Guid sb ? names.GetValueOrDefault(sb.ToString()) : null,
                ReviewedAt = sheet?.ReviewedAt,
                ReviewedBy = sheet?.ReviewedBy is Guid rb ? names.GetValueOrDefault(rb.ToString()) : null,
                ReviewNote = sheet?.ReviewNote,
                ShowsDifferences = showDiffs,
                Total = total,
                ActiveProducts = activeIds.Count,
                Counted = allLines.Count,
                Mismatched = showDiffs ? allLines.Count(l => l.Difference != 0) : null,
                UnitsOver = showDiffs ? allLines.Where(l => l.Difference > 0).Sum(l => l.Difference) : null,
                UnitsShort = showDiffs ? -allLines.Where(l => l.Difference < 0).Sum(l => l.Difference) : null,
                Items = pageItems.Select(p => new StockCountItemDto
                {
                    ProductId = p.Id,
                    Name = p.Name ?? string.Empty,
                    ProductCode = p.ProductCode ?? string.Empty,
                    Barcode = string.IsNullOrWhiteSpace(p.Barcode) ? null : p.Barcode,
                    Category = p.Category,
                    Count = pageLines.TryGetValue(p.Id, out var line) ? ToDto(line, names, showDiffs) : null
                }).ToList()
            });
        }

        // Months that have a count, newest first.
        [HttpGet("months")]
        public ActionResult<List<StockCountMonthDto>> Months()
        {
            if (!CanView) return Forbid();
            var sheets = _unitOfWork.Query<StockCountSheet>()
                .Select(s => new { s.Period, s.Status, Counted = s.Lines.Count() })
                .ToList();
            return Ok(sheets.OrderByDescending(s => s.Period)
                .Select(s => new StockCountMonthDto { Period = s.Period, Status = s.Status, Counted = s.Counted }).ToList());
        }

        // Saves (or replaces) one item's count on the month's draft, starting the draft if needed.
        [HttpPost("{period}/lines")]
        [Authorize(Policy = P.STOCK_COUNT)]
        public async Task<IActionResult> SaveLine(string period, SaveStockCountRequest request, CancellationToken ct = default)
        {
            if (!IsPeriod(period)) return BadRequest(new { error = "Pick a month." });
            if (request.CountedQuantity < 0) return BadRequest(new { error = "The count can't be below zero." });

            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(request.ProductId, ct);
            if (product == null || !product.IsActive) return BadRequest(new { error = "This item is no longer in the catalog." });

            var now = DateTime.UtcNow;
            var sheet = FindSheet(period);
            if (sheet != null && sheet.Status != StockCountSheet.Draft)
                return Conflict(new { error = $"The {MonthName(period)} count was already {sheet.Status.ToLowerInvariant()}, so it can't be changed." });
            if (sheet == null)
            {
                sheet = new StockCountSheet
                {
                    Period = period,
                    Status = StockCountSheet.Draft,
                    LocationId = await Mercurius.Services.CurrentLocation.GetIdAsync(_unitOfWork, User),
                    CreatedDate = now,
                    CreatedBy = UserId
                };
                await _unitOfWork.Repository<StockCountSheet>().AddAsync(sheet, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }

            var line = _unitOfWork.Query<StockCount>().FirstOrDefault(c => c.SheetId == sheet.Id && c.ProductId == product.Id);
            var isNew = line == null;
            line ??= new StockCount { SheetId = sheet.Id, ProductId = product.Id };
            line.CountedQuantity = request.CountedQuantity;
            line.SystemQuantity = product.CurrentStock;
            line.Difference = request.CountedQuantity - product.CurrentStock;
            line.CountedAt = request.CountedAt is DateTime at && at.ToUniversalTime() < now ? at.ToUniversalTime() : now;
            line.CountedBy = UserId;
            line.UpdatedDate = now;
            line.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            if (isNew) await _unitOfWork.Repository<StockCount>().AddAsync(line, ct);
            else await _unitOfWork.Repository<StockCount>().UpdateAsync(line, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            return Ok(ToDto(line, UserNames(new[] { line.CountedBy }), CanApprove));
        }

        // Takes an item's count off the draft (entered by mistake). Removing one that isn't there is fine.
        [HttpDelete("{period}/lines/{productId:int}")]
        [Authorize(Policy = P.STOCK_COUNT)]
        public async Task<IActionResult> RemoveLine(string period, int productId, CancellationToken ct = default)
        {
            if (!IsPeriod(period)) return BadRequest(new { error = "Pick a month." });
            var sheet = FindSheet(period);
            if (sheet == null) return NoContent();
            if (sheet.Status != StockCountSheet.Draft)
                return Conflict(new { error = $"The {MonthName(period)} count was already {sheet.Status.ToLowerInvariant()}, so it can't be changed." });
            var line = _unitOfWork.Query<StockCount>().FirstOrDefault(c => c.SheetId == sheet.Id && c.ProductId == productId);
            if (line == null) return NoContent();
            await _unitOfWork.Repository<StockCount>().DeleteAsync(line.Id, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        // Finalizes the draft for approval.
        [HttpPost("{period}/submit")]
        [Authorize(Policy = P.STOCK_COUNT)]
        public async Task<IActionResult> Submit(string period, CancellationToken ct = default)
        {
            if (!IsPeriod(period)) return BadRequest(new { error = "Pick a month." });
            var sheet = FindSheet(period);
            if (sheet == null || !_unitOfWork.Query<StockCount>().Any(c => c.SheetId == sheet.Id))
                return BadRequest(new { error = "Count at least one item before submitting." });
            if (sheet.Status != StockCountSheet.Draft)
                return Conflict(new { error = $"This count was already {sheet.Status.ToLowerInvariant()}." });
            sheet.Status = StockCountSheet.Submitted;
            sheet.SubmittedAt = DateTime.UtcNow;
            sheet.SubmittedBy = UserId;
            await _unitOfWork.Repository<StockCountSheet>().UpdateAsync(sheet, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new { status = sheet.Status });
        }

        // Sends a submitted count back to the staff as a draft, with a note saying what to fix.
        [HttpPost("{period}/return")]
        [Authorize(Policy = P.STOCK_COUNT_APPROVE)]
        public async Task<IActionResult> Return(string period, StockCountReviewRequest request, CancellationToken ct = default)
        {
            if (!IsPeriod(period)) return BadRequest(new { error = "Pick a month." });
            var sheet = FindSheet(period);
            if (sheet == null || sheet.Status != StockCountSheet.Submitted)
                return Conflict(new { error = "Only a submitted count can be sent back." });
            sheet.Status = StockCountSheet.Draft;
            sheet.ReviewedAt = DateTime.UtcNow;
            sheet.ReviewedBy = UserId;
            sheet.ReviewNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            await _unitOfWork.Repository<StockCountSheet>().UpdateAsync(sheet, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new { status = sheet.Status });
        }

        // Approves a submitted count: every difference becomes an adjustment, all in one transaction.
        [HttpPost("{period}/approve")]
        [Authorize(Policy = P.STOCK_COUNT_APPROVE)]
        public Task<IActionResult> Approve(string period, StockCountReviewRequest request, CancellationToken ct = default) =>
            Mercurius.Services.ConcurrencyRetry.RunAsync(_unitOfWork, () => ApproveAsync(period, request, ct), ct);

        private async Task<IActionResult> ApproveAsync(string period, StockCountReviewRequest request, CancellationToken ct)
        {
            if (!IsPeriod(period)) return BadRequest(new { error = "Pick a month." });
            var sheet = FindSheet(period);
            if (sheet == null || sheet.Status != StockCountSheet.Submitted)
                return Conflict(new { error = sheet?.Status == StockCountSheet.Approved ? "This count was already approved." : "Only a submitted count can be approved." });

            var now = DateTime.UtcNow;
            var userId = UserId;
            var locationId = await Mercurius.Services.CurrentLocation.GetIdAsync(_unitOfWork, User);
            var month = MonthName(period);
            var lines = _unitOfWork.Query<StockCount>().Where(c => c.SheetId == sheet.Id).ToList();
            var applied = 0;

            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                AdjustmentReason? more = null, less = null;
                foreach (var line in lines.Where(l => l.Difference != 0))
                {
                    var reason = line.Difference > 0
                        ? more ??= await GetOrCreateReasonAsync(true, ct)
                        : less ??= await GetOrCreateReasonAsync(false, ct);
                    var adjustment = new Adjustment
                    {
                        ProductId = line.ProductId,
                        ReasonId = reason.Id,
                        Quantity = Math.Abs(line.Difference),
                        AdjustmentDate = now,
                        Note = $"{month} count: {Qty(line.CountedQuantity)} on the shelf, system had {Qty(line.SystemQuantity)}."
                               + (line.Note == null ? "" : " " + line.Note),
                        LocationId = locationId,
                        CreatedDate = now,
                        CreatedBy = userId,
                        IsActive = true
                    };
                    await _unitOfWork.Repository<Adjustment>().AddAsync(adjustment, ct);
                    await _unitOfWork.SaveChangesAsync(ct);
                    await _adjustmentService.ApplyAsync(adjustment, ct);
                    line.AdjustmentId = adjustment.Id;
                    await _unitOfWork.Repository<StockCount>().UpdateAsync(line, ct);
                    applied++;
                }
                sheet.Status = StockCountSheet.Approved;
                sheet.ReviewedAt = now;
                sheet.ReviewedBy = userId;
                sheet.ReviewNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
                await _unitOfWork.Repository<StockCountSheet>().UpdateAsync(sheet, ct);
                await _unitOfWork.SaveChangesAsync(ct);
                await _unitOfWork.CommitTransactionAsync(ct);
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }

            return Ok(new { status = sheet.Status, adjustments = applied });
        }

        private static string Qty(decimal q) => q.ToString("0.##", CultureInfo.InvariantCulture);

        // Created active so they show (and can be described) under Settings → Adjustment reasons.
        private async Task<AdjustmentReason> GetOrCreateReasonAsync(bool inbound, CancellationToken ct)
        {
            var name = inbound ? MoreReason : LessReason;
            var found = (await _unitOfWork.Repository<AdjustmentReason>().FindAsync(r => r.Name == name, ct)).FirstOrDefault();
            if (found != null) return found;
            var created = new AdjustmentReason
            {
                Name = name,
                Description = inbound ? "The monthly count found more on the shelf than the system had."
                                      : "The monthly count found less on the shelf than the system had.",
                IsActive = true,
                IsInbound = inbound,
                CssClass = string.Empty
            };
            await _unitOfWork.Repository<AdjustmentReason>().AddAsync(created, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return created;
        }

        private Dictionary<string, string> UserNames(IEnumerable<Guid> ids)
        {
            var keys = ids.Distinct().Select(g => g.ToString()).ToList();
            if (keys.Count == 0) return new Dictionary<string, string>();
            return _unitOfWork.Query<Mercurius.Repo.IdentityModel.MercuriusUser>().Where(u => keys.Contains(u.Id))
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToList()
                .ToDictionary(u => u.Id, u => ($"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } n) ? n : (u.Email ?? ""));
        }

        private static StockCountLineDto ToDto(StockCount c, Dictionary<string, string> names, bool showDiffs) => new()
        {
            ProductId = c.ProductId,
            CountedQuantity = c.CountedQuantity,
            SystemQuantity = showDiffs ? c.SystemQuantity : null,
            Difference = showDiffs ? c.Difference : null,
            CountedAt = c.CountedAt,
            CountedBy = names.GetValueOrDefault(c.CountedBy.ToString()),
            Note = c.Note
        };
    }
}
