using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Auditing;
using Mercurius.Services.Loyverse;
using Mercurius.Shared.Loyverse;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// The Loyverse connection and sync (Settings, Loyverse sync). The access token is stored encrypted
    /// and never sent back to the browser. A sync runs in the background (LoyverseSyncBackgroundService)
    /// and is polled for progress, like the CSV import. Online only: it needs Loyverse's servers.
    /// </summary>
    [ApiController]
    [Route("api/admin/loyverse")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_LOYVERSE_SYNC)]
    public class LoyverseApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly LoyverseSyncService _sync;
        private readonly LoyverseClient _client;
        private readonly LoyverseSyncTracker _tracker;
        private readonly IAuditLogger _audit;
        private readonly ILogger<LoyverseApiController> _logger;

        public LoyverseApiController(IUnitOfWork unitOfWork, LoyverseSyncService sync, LoyverseClient client,
            LoyverseSyncTracker tracker, IAuditLogger audit, ILogger<LoyverseApiController> logger)
        {
            _unitOfWork = unitOfWork; _sync = sync; _client = client; _tracker = tracker; _audit = audit; _logger = logger;
        }

        private int TenantId => int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var id) ? id : 0;
        private Guid UserId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

        private async Task<IntegrationSetting?> FindSettingAsync(CancellationToken ct) =>
            (await _unitOfWork.Repository<IntegrationSetting>().FindAsync(s => s.Provider == LoyverseSyncService.Provider, ct)).FirstOrDefault();

        [HttpGet("settings")]
        public async Task<ActionResult<LoyverseSettingsDto>> GetSettings(CancellationToken ct)
        {
            var setting = await FindSettingAsync(ct);
            return Ok(new LoyverseSettingsDto
            {
                HasToken = !string.IsNullOrEmpty(setting?.ProtectedToken),
                LastSyncUtc = setting?.LastSyncUtc,
                LastSyncSummary = setting?.LastSyncSummary,
                LastError = setting?.LastError,
                LastAttemptUtc = setting?.LastAttemptUtc,
                AutoSyncMinutes = setting?.AutoSyncMinutes
            });
        }

        [HttpPut("token")]
        public async Task<IActionResult> SaveToken([FromBody] SaveLoyverseTokenRequest request, CancellationToken ct)
        {
            var token = (request.Token ?? "").Trim();
            if (token.Length < 8 || token.Any(char.IsWhiteSpace)) return BadRequest(new { error = "Paste the access token exactly as Loyverse shows it." });

            var setting = await FindSettingAsync(ct);
            if (setting == null)
            {
                setting = new IntegrationSetting { Provider = LoyverseSyncService.Provider, AutoSyncMinutes = LoyverseAutoSyncTimes.Default };
                await _unitOfWork.Repository<IntegrationSetting>().AddAsync(setting, ct);
            }
            setting.ProtectedToken = _sync.Protect(token);
            setting.SyncedUntilUtc = null; // it can be another shop's: the next sync reads everything
            setting.LastError = null;
            setting.UpdatedUtc = DateTime.UtcNow;
            if (setting.Id != 0) await _unitOfWork.Repository<IntegrationSetting>().UpdateAsync(setting, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        [HttpPut("auto-sync")]
        public async Task<IActionResult> SaveAutoSync([FromBody] SaveLoyverseAutoSyncRequest request, CancellationToken ct)
        {
            if (request.Minutes is int minutes && !LoyverseAutoSyncTimes.Choices.Contains(minutes)) return BadRequest(new { error = "Choose how often from the list." });
            if (await FindSettingAsync(ct) is not { } setting) return BadRequest(new { error = "Save a Loyverse access token first." });
            if (setting.AutoSyncMinutes == null) setting.LastAttemptUtc = null; // switched on: the first one starts within a minute
            setting.AutoSyncMinutes = request.Minutes;
            setting.UpdatedUtc = DateTime.UtcNow;
            await _unitOfWork.Repository<IntegrationSetting>().UpdateAsync(setting, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        [HttpDelete("token")]
        public async Task<IActionResult> RemoveToken(CancellationToken ct)
        {
            var setting = await FindSettingAsync(ct);
            if (setting != null)
            {
                setting.ProtectedToken = null;
                setting.UpdatedUtc = DateTime.UtcNow;
                await _unitOfWork.Repository<IntegrationSetting>().UpdateAsync(setting, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }
            return NoContent();
        }

        [HttpPost("test")]
        public async Task<ActionResult<LoyverseConnectionDto>> Test(CancellationToken ct)
        {
            var token = await _sync.GetTokenAsync(TenantId, ct);
            if (token == null) return Ok(new LoyverseConnectionDto { Ok = false, Error = "No access token is saved yet." });
            try
            {
                var merchant = await _client.GetMerchantAsync(token, ct);
                return Ok(new LoyverseConnectionDto { Ok = true, BusinessName = merchant?.BusinessName });
            }
            catch (LoyverseAuthException ex)
            {
                _logger.LogWarning("Loyverse connection test: the access token was refused");
                return Ok(new LoyverseConnectionDto { Ok = false, Error = ex.Message });
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "Loyverse connection test: Loyverse could not be reached");
                return Ok(new LoyverseConnectionDto { Ok = false, Error = "Could not reach Loyverse. Check the connection and try again." });
            }
        }

        [HttpPost("sync")]
        public async Task<IActionResult> Start([FromBody] StartLoyverseSyncRequest? request, CancellationToken ct)
        {
            request ??= new StartLoyverseSyncRequest();
            var job = new LoyverseSyncJob
            {
                TenantId = TenantId,
                UserId = UserId,
                LocationId = await CurrentLocation.GetIdAsync(_unitOfWork, User),
                UpdateStock = request.UpdateStock,
                ImportSales = request.ImportSales,
                UtcOffsetMinutes = Math.Clamp(request.UtcOffsetMinutes
                    ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes, -14 * 60, 14 * 60)
            };
            var result = await _sync.StartAsync(job, ct);
            if (result == LoyverseSyncService.StartResult.NoToken) return BadRequest(new { error = "Save a Loyverse access token first." });
            if (result == LoyverseSyncService.StartResult.AlreadyRunning) return Conflict(new { error = "A sync is already running." });
            await _audit.LogAsync(AuditActions.LoyverseSyncStarted, "Started the Loyverse sync", request, ct: ct);
            return Accepted();
        }

        [HttpGet("status")]
        public ActionResult<LoyverseSyncStatusDto> Status() => Ok(_tracker.Get(TenantId));
    }
}
