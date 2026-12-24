using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Auditing;
using Mercurius.Services.Loyverse;
using Mercurius.Shared.GCash;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// The Cash & GCash page and dashboard widget: what the branch's wallet and drawer should hold (GCashLedger), and the counts, withdrawals and
    /// top-ups staff enter. Offline: a day opened before is served from the saved copy, and adding an entry is queued
    /// (OfflineWriteHandler), recorded once by its SyncId. Fees, cancelling and fetching from Loyverse are online only.
    /// </summary>
    [ApiController]
    [Route("api/gcash")]
    [Authorize(Policy = P.GCASH)]
    public class GCashApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly LoyverseSyncService _sync;
        private readonly LoyverseSyncTracker _tracker;
        private readonly IAuditLogger _audit;

        public GCashApiController(IUnitOfWork unitOfWork, LoyverseSyncService sync, LoyverseSyncTracker tracker, IAuditLogger audit)
        {
            _unitOfWork = unitOfWork; _sync = sync; _tracker = tracker; _audit = audit;
        }

        private int TenantId => int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var id) ? id : 0;
        private Guid UserId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
        private bool Can(string permission) => User.HasClaim(MercuriusClaimTypes.AccessPages, permission);

        private static int Offset(int? minutes) =>
            Math.Clamp(minutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes, -14 * 60, 14 * 60);

        // One day at the current branch: date is the viewer's calendar day (default today), never past today.
        [HttpGet]
        public async Task<ActionResult<GCashPageDto>> Get(DateTime? date = null, int? utcOffsetMinutes = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var offset = TimeSpan.FromMinutes(Offset(utcOffsetMinutes));
            var today = (DateTime.UtcNow + offset).Date;
            var day = date?.Date ?? today;
            if (day > today) day = today;

            var page = new GCashLedger(_unitOfWork).Day(await CurrentLocation.GetIdAsync(_unitOfWork, User), day, offset, GCashRules.Permissions.Where(Can).ToList());
            var loyverse = (await _unitOfWork.Repository<IntegrationSetting>().FindAsync(s => s.Provider == LoyverseSyncService.Provider, ct)).FirstOrDefault();
            page.LoyverseConnected = !string.IsNullOrEmpty(loyverse?.ProtectedToken);
            page.LoyverseSyncedUtc = loyverse?.LastSyncUtc;
            page.LoyverseSyncing = _tracker.Get(TenantId).Status == "Running";
            return Ok(page);
        }

        // A month's bank deposits at the current branch (month: any day in it, default this month).
        [HttpGet("deposits")]
        public async Task<ActionResult<List<GCashMovementDto>>> Deposits(DateTime? month = null, int? utcOffsetMinutes = null)
        {
            var offset = TimeSpan.FromMinutes(Offset(utcOffsetMinutes));
            return Ok(new GCashLedger(_unitOfWork).Deposits(await CurrentLocation.GetIdAsync(_unitOfWork, User), month ?? DateTime.UtcNow + offset, offset));
        }

        [HttpPost("entries")]
        public async Task<IActionResult> AddEntry(SaveGCashEntryRequest request, CancellationToken ct = default)
        {
            if (GCashRules.CheckEntry(request.Account, request.Kind, request.Amount) is string error) return BadRequest(new { error });
            if (!GCashRules.MayRecord(request.Account, request.Kind, Can))
                return StatusCode(StatusCodes.Status403Forbidden, new { error = "Your role can't record this. Ask an administrator." });
            if (GCashRules.CheckNote(request.Kind, request.Note) is string missing) return BadRequest(new { error = missing });
            if (request.SyncId == Guid.Empty) return BadRequest(new { error = "The entry has no id." });
            var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            if (note?.Length > GCashRules.MaxNoteLength) return BadRequest(new { error = $"The note can be at most {GCashRules.MaxNoteLength} characters." });
            if ((await _unitOfWork.Repository<GCashEntry>().FindAsync(e => e.SyncId == request.SyncId, ct)).Any()) return Ok();

            var now = DateTime.UtcNow;
            var at = request.AtUtc?.ToUniversalTime() ?? now;
            await _unitOfWork.Repository<GCashEntry>().AddAsync(new GCashEntry
            {
                SyncId = request.SyncId,
                LocationId = await CurrentLocation.GetIdAsync(_unitOfWork, User),
                Account = request.Account,
                Kind = request.Kind,
                Amount = request.Amount,
                FromOther = request.FromOther && request.Kind == GCashEntryKinds.TopUp,
                EntryDate = at > now ? now : at,
                Note = note,
                CreatedDate = now,
                CreatedBy = UserId,
                IsActive = true
            }, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok();
        }

        // Entered by mistake: only a manager cancels it, never the person who recorded it, so money taken can't be hidden.
        // It stops counting and stays on the page as cancelled.
        [HttpDelete("entries/{id:int}")]
        [Authorize(Policy = P.GCASH_MANAGE)]
        public async Task<IActionResult> RemoveEntry(int id, CancellationToken ct = default)
        {
            var entry = await _unitOfWork.Repository<GCashEntry>().GetByIdAsync(id, ct);
            if (entry == null) return NotFound(new { error = "This entry is no longer here." });
            if (!GCashRules.MayRecord(entry.Account, entry.Kind, Can)) return Forbid(); // taking it off changes the balance too
            if (!entry.IsActive) return NoContent();
            entry.IsActive = false;
            entry.CancelledBy = UserId;
            entry.CancelledDate = DateTime.UtcNow;
            await _unitOfWork.Repository<GCashEntry>().UpdateAsync(entry, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        // Replaces the whole fee table.
        [HttpPut("fees")]
        [Authorize(Policy = P.GCASH_MANAGE)]
        public async Task<IActionResult> SaveFees(SaveGCashFeesRequest request, CancellationToken ct = default)
        {
            if (GCashRules.CheckBrackets(request.Brackets) is string error) return BadRequest(new { error });
            var repo = _unitOfWork.Repository<GCashFeeBracket>();
            foreach (var old in await repo.GetAllAsync(ct)) await repo.DeleteAsync(old.Id, ct);
            foreach (var b in request.Brackets) await repo.AddAsync(new GCashFeeBracket { UpTo = b.UpTo, Fee = b.Fee }, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        // Fetches the latest receipts from Loyverse, the same sync as Settings → Loyverse Sync. Open to anyone who
        // checks the balance: a check without the day's last sales would always look wrong.
        [HttpPost("loyverse-sync")]
        public async Task<IActionResult> StartSync(StartGCashSyncRequest request, CancellationToken ct = default)
        {
            var result = await _sync.StartAsync(new LoyverseSyncJob
            {
                TenantId = TenantId,
                UserId = UserId,
                LocationId = await CurrentLocation.GetIdAsync(_unitOfWork, User),
                UtcOffsetMinutes = Offset(request.UtcOffsetMinutes)
            }, ct);
            if (result == LoyverseSyncService.StartResult.NoToken) return BadRequest(new { error = "Loyverse isn't connected." });
            if (result == LoyverseSyncService.StartResult.Started) await _audit.LogAsync(AuditActions.LoyverseSyncStarted, "Started the Loyverse sync from Cash & GCash", ct: ct);
            return Accepted(); // or it is running already, and the page just waits for it
        }
    }
}
