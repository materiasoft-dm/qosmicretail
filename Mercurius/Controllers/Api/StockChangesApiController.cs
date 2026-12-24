using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Loyverse;
using Mercurius.Services.Notifications;
using Mercurius.Shared.Adjustments;
using Mercurius.Shared.Common;
using Mercurius.Shared.GCash;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// "Adjust stock" on a product's page, and Inventory → Stock Approvals. Someone who may change stock themselves (ADJUSTMENTS_CREATE, or
    /// ADJUSTMENTS_APPROVE) changes it at once. What anyone else enters (ADJUSTMENTS_REQUEST) waits as a StockChange until someone with
    /// ADJUSTMENTS_APPROVE approves it, and only then does an adjustment move the stock, in the name of whoever asked. Approvers see it in the bell,
    /// and on the phones where they turned notifications on (StockChangeAlerts).
    /// Offline: "Adjust stock" is queued (OfflineWriteHandler; its Idempotency-Key makes a resend safe). Approving, declining and taking back are online only.
    /// </summary>
    [ApiController]
    [Route("api/stock-changes")]
    [Authorize]
    public class StockChangesApiController : ControllerBase
    {
        public const string CorrectionUpReason = "Stock correction";
        public const string CorrectionDownReason = "Stock correction (decrease)";

        // The app writes these itself, so nobody picks them as a reason.
        private static readonly List<string> OwnReasons = new()
        {
            LoyverseSyncService.StockInReason, LoyverseSyncService.StockOutReason, LoyverseSyncService.SyncInReason, LoyverseSyncService.SyncOutReason,
            LoyverseSyncService.RefundStockReason, LoyverseSyncService.SaleCancelledReason, LoyverseSyncService.RefundCancelledReason,
            StockCountApiController.MoreReason, StockCountApiController.LessReason,
            ProductImportBackgroundService.StockInReason, ProductImportBackgroundService.StockOutReason
        };

        private readonly IUnitOfWork _unitOfWork;
        private readonly AdjustmentService _adjustmentService;
        private readonly StockChangeAlerts _alerts;

        public StockChangesApiController(IUnitOfWork unitOfWork, AdjustmentService adjustmentService, StockChangeAlerts alerts)
        {
            _unitOfWork = unitOfWork;
            _adjustmentService = adjustmentService;
            _alerts = alerts;
        }

        private Guid UserId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
        private bool Can(string permission) => User.HasClaim(MercuriusClaimTypes.AccessPages, permission);
        private bool MayApprove => Can(P.ADJUSTMENTS_APPROVE);
        private bool ChangesAtOnce => MayApprove || Can(P.ADJUSTMENTS_CREATE);
        private bool MayAdjust => ChangesAtOnce || Can(P.ADJUSTMENTS_REQUEST);

        [HttpGet("product/{productId:int}")]
        public async Task<ActionResult<ProductStockDto>> GetForProduct(int productId, CancellationToken ct = default)
        {
            if (!MayAdjust) return Forbid();
            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(productId, ct);
            if (product == null) return NotFound();
            return Ok(new ProductStockDto
            {
                CurrentStock = product.CurrentStock,
                ChangesAtOnce = ChangesAtOnce,
                CanApprove = MayApprove,
                Reasons = Reasons(),
                Waiting = ToDtos(_unitOfWork.Query<StockChange>()
                    .Where(c => c.ProductId == productId && c.Status == StockChangeStatus.Waiting).OrderBy(c => c.RequestedAt).ToList())
            });
        }

        // Stock Approvals. An approver sees everyone's; anyone else only what they asked for themselves.
        [HttpGet]
        public ActionResult<ListResultDto<StockChangeDto>> Get(bool waiting = true, int page = 1, int pageSize = 50, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (!MayApprove && !Can(P.ADJUSTMENTS_REQUEST)) return Forbid();
            page = Math.Max(page, 1);
            pageSize = Math.Clamp(pageSize, 1, 200);

            var me = UserId;
            var query = _unitOfWork.Query<StockChange>();
            query = waiting ? query.Where(c => c.Status == StockChangeStatus.Waiting) : query.Where(c => c.Status != StockChangeStatus.Waiting);
            if (!MayApprove) query = query.Where(c => c.RequestedBy == me);
            var total = query.Count();
            var ordered = waiting ? query.OrderBy(c => c.RequestedAt).ThenBy(c => c.Id) : query.OrderByDescending(c => c.DecidedAt).ThenByDescending(c => c.Id);
            return Ok(new ListResultDto<StockChangeDto> { Items = ToDtos(ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList()), Total = total });
        }

        [HttpPost]
        public Task<IActionResult> Create(CreateStockChangeRequest request, CancellationToken ct = default) =>
            ConcurrencyRetry.RunAsync(_unitOfWork, () => CreateAsync(request, ct), ct);

        private async Task<IActionResult> CreateAsync(CreateStockChangeRequest request, CancellationToken ct)
        {
            if (!MayAdjust) return Forbid();
            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(request.ProductId, ct);
            if (product == null) return BadRequest(new { error = "This item is no longer in the catalog." });
            if (GCashItems.IsGCash(product.GCashKind)) return BadRequest(new { error = "A GCash item has no stock." });
            if (request.Difference == 0) return BadRequest(new { error = "The new stock is the same as the stock now." });
            if (request.Note?.Trim().Length > StockChangeRules.MaxNoteLength)
                return BadRequest(new { error = $"The note can be at most {StockChangeRules.MaxNoteLength} characters." });

            var adds = request.Difference > 0;
            var reason = request.ReasonId > 0 ? await _unitOfWork.Repository<AdjustmentReason>().GetByIdAsync(request.ReasonId, ct) : await CorrectionReasonAsync(adds, ct);
            if (reason is not { IsActive: true } || reason.IsInbound != adds) return BadRequest(new { error = "Choose a reason." });

            var now = DateTime.UtcNow;
            var asked = request.RequestedAt?.ToUniversalTime() ?? now;
            var change = new StockChange
            {
                ProductId = product.Id,
                LocationId = await CurrentLocation.GetIdAsync(_unitOfWork, User),
                ReasonId = reason.Id,
                Status = StockChangeStatus.Waiting,
                Difference = request.Difference,
                StockSeen = request.StockSeen,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                RequestedAt = asked > now ? now : asked,
                RequestedBy = UserId
            };
            if (!ChangesAtOnce)
            {
                await _unitOfWork.Repository<StockChange>().AddAsync(change, ct);
                await _unitOfWork.SaveChangesAsync(ct);
                _alerts.Asked(change.TenantId);
                return Ok(new { status = StockChangeStatus.Waiting });
            }

            await InTransactionAsync(() => AdjustAsync(change, change.RequestedAt, ct), ct);
            return Ok(new { status = StockChangeStatus.Approved });
        }

        [HttpPost("{id:int}/approve")]
        [Authorize(Policy = P.ADJUSTMENTS_APPROVE)]
        public Task<IActionResult> Approve(int id, CancellationToken ct = default) => DecideAsync(id, StockChangeStatus.Approved, null, ct);

        [HttpPost("{id:int}/decline")]
        [Authorize(Policy = P.ADJUSTMENTS_APPROVE)]
        public Task<IActionResult> Decline(int id, DeclineStockChangeRequest request, CancellationToken ct = default) => DecideAsync(id, StockChangeStatus.Declined, request.Note, ct);

        // Taken back by the person who asked.
        [HttpPost("{id:int}/withdraw")]
        public Task<IActionResult> Withdraw(int id, CancellationToken ct = default) => DecideAsync(id, StockChangeStatus.Withdrawn, null, ct);

        private Task<IActionResult> DecideAsync(int id, string decision, string? note, CancellationToken ct) => ConcurrencyRetry.RunAsync<IActionResult>(_unitOfWork, async () =>
        {
            var change = await _unitOfWork.Repository<StockChange>().GetByIdAsync(id, ct);
            if (change == null || (decision == StockChangeStatus.Withdrawn && change.RequestedBy != UserId)) return NotFound(new { error = "This stock change is no longer here." });
            if (change.Status != StockChangeStatus.Waiting) return Conflict(new { error = $"This stock change was already {change.Status.ToLowerInvariant()}." });
            if (note?.Trim().Length > StockChangeRules.MaxNoteLength)
                return BadRequest(new { error = $"The note can be at most {StockChangeRules.MaxNoteLength} characters." });

            await InTransactionAsync(async () =>
            {
                change.Status = decision;
                change.DecidedAt = DateTime.UtcNow;
                change.DecidedBy = UserId;
                change.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
                if (decision == StockChangeStatus.Approved) change.AdjustmentId = await AdjustAsync(change, change.DecidedAt.Value, ct);
                await _unitOfWork.Repository<StockChange>().UpdateAsync(change, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }, ct);
            return NoContent();
        }, ct);

        private async Task InTransactionAsync(Func<Task> work, CancellationToken ct)
        {
            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                await work();
                await _unitOfWork.CommitTransactionAsync(ct);
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }
        }

        private async Task<int> AdjustAsync(StockChange change, DateTime movedAt, CancellationToken ct)
        {
            var adjustment = new Adjustment
            {
                ProductId = change.ProductId,
                ReasonId = change.ReasonId,
                Quantity = Math.Abs(change.Difference),
                AdjustmentDate = movedAt,
                Note = change.Note ?? string.Empty,
                LocationId = change.LocationId,
                CreatedDate = DateTime.UtcNow,
                CreatedBy = change.RequestedBy,
                IsActive = true
            };
            await _unitOfWork.Repository<Adjustment>().AddAsync(adjustment, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            await _adjustmentService.ApplyAsync(adjustment, ct);
            return adjustment.Id;
        }

        // The business's own reasons, and a plain correction for when none of them fits.
        private List<AdjustmentReasonOptionDto> Reasons()
        {
            var reasons = _unitOfWork.Query<AdjustmentReason>().Where(r => !OwnReasons.Contains(r.Name)).OrderBy(r => r.Name).ToList();
            var offered = reasons.Where(r => r.IsActive).Select(r => new AdjustmentReasonOptionDto { Id = r.Id, Name = r.Name, IsInbound = r.IsInbound }).ToList();
            foreach (var adds in new[] { true, false })
            {
                if (reasons.All(r => r.Name != CorrectionName(adds))) offered.Add(new AdjustmentReasonOptionDto { Id = 0, Name = CorrectionName(adds), IsInbound = adds });
            }
            return offered;
        }

        private static string CorrectionName(bool adds) => adds ? CorrectionUpReason : CorrectionDownReason;

        // Made on first use; after that it is one of the business's reasons, to rename or switch off in Settings.
        private async Task<AdjustmentReason> CorrectionReasonAsync(bool adds, CancellationToken ct)
        {
            var name = CorrectionName(adds);
            if ((await _unitOfWork.Repository<AdjustmentReason>().FindAsync(r => r.Name == name, ct)).FirstOrDefault() is { } found) return found;
            var created = new AdjustmentReason
            {
                Name = name,
                Description = adds ? "There was more on the shelf than the system had." : "There was less on the shelf than the system had.",
                IsActive = true,
                IsInbound = adds
            };
            await _unitOfWork.Repository<AdjustmentReason>().AddAsync(created, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return created;
        }

        private List<StockChangeDto> ToDtos(List<StockChange> changes)
        {
            var productIds = changes.Select(c => c.ProductId).Distinct().ToList();
            var products = _unitOfWork.Query<Product>().Where(p => productIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Name, p.ProductCode, p.CurrentStock }).ToDictionary(p => p.Id);
            var reasonIds = changes.Select(c => c.ReasonId).Distinct().ToList();
            var reasons = _unitOfWork.Query<AdjustmentReason>().Where(r => reasonIds.Contains(r.Id)).ToDictionary(r => r.Id, r => r.Name);
            var branches = _unitOfWork.Query<Location>().ToDictionary(l => l.Id, l => l.Name);
            var people = StaffNames.Of(_unitOfWork, changes.SelectMany(c => new[] { c.RequestedBy, c.DecidedBy ?? c.RequestedBy }));
            return changes.Select(c => new StockChangeDto
            {
                Id = c.Id,
                Status = c.Status,
                ProductId = c.ProductId,
                ProductName = products[c.ProductId].Name ?? string.Empty,
                ProductCode = products[c.ProductId].ProductCode ?? string.Empty,
                Difference = c.Difference,
                StockSeen = c.StockSeen,
                CurrentStock = products[c.ProductId].CurrentStock,
                ReasonName = reasons[c.ReasonId],
                Note = c.Note,
                BranchName = branches.Count > 1 ? branches.GetValueOrDefault(c.LocationId) : null,
                RequestedAt = c.RequestedAt,
                RequestedBy = people.GetValueOrDefault(c.RequestedBy),
                IsMine = c.RequestedBy == UserId,
                DecidedAt = c.DecidedAt,
                DecidedBy = c.DecidedBy is Guid by ? people.GetValueOrDefault(by) : null,
                DecisionNote = c.DecisionNote
            }).ToList();
        }
    }
}
