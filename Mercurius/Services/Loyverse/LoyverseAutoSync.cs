using Mercurius.Repo.Repositories;
using Mercurius.Shared.Loyverse;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services.Loyverse
{
    /// <summary>
    /// Starts the Loyverse sync by itself for the businesses that have it on (Settings → Loyverse Sync), once someone has run the first one and
    /// seen what it brings over. It looks every minute, so a sync that came due while the site was asleep, because nobody had Mercurius open,
    /// starts as soon as somebody opens it.
    /// </summary>
    public sealed class LoyverseAutoSync : BackgroundService
    {
        // Nobody's device is there to say what time it is; Claude's tools count in the same time (ClaudeConnection).
        private const int UtcOffsetMinutes = 8 * 60;

        private readonly IServiceScopeFactory _scopes;
        private readonly LoyverseSyncService _sync;
        private readonly TenantStatus _tenants;
        private readonly ILogger<LoyverseAutoSync> _logger;
        private readonly TimeSpan _lookEvery;

        public LoyverseAutoSync(IServiceScopeFactory scopes, LoyverseSyncService sync, TenantStatus tenants, IConfiguration config, ILogger<LoyverseAutoSync> logger)
        {
            _scopes = scopes;
            _sync = sync;
            _tenants = tenants;
            _logger = logger;
            _lookEvery = TimeSpan.FromSeconds(config.GetValue("Loyverse:AutoSyncCheckSeconds", 60));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(_lookEvery);
            do
            {
                try
                {
                    await StartDueAsync(DateTime.UtcNow, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Couldn't check whether a Loyverse sync is due");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }

        internal async Task StartDueAsync(DateTime now, CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MercuriusDbContext>();
            var connected = await db.IntegrationSettings.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.Provider == LoyverseSyncService.Provider && s.ProtectedToken != null && s.AutoSyncMinutes != null && s.LastSyncUtc != null)
                .Select(s => new { s.Id, s.TenantId, s.AutoSyncMinutes, s.LastAttemptUtc }).ToListAsync(ct);
            foreach (var shop in connected)
            {
                if (LoyverseAutoSyncTimes.Next(shop.AutoSyncMinutes, shop.LastAttemptUtc) > now || !await _tenants.IsActiveAsync(shop.TenantId)) continue;
                // While a new version is being published, the old one can still run beside it: only the one that gets to move the time starts a sync.
                var isMine = await db.IntegrationSettings.IgnoreQueryFilters().Where(s => s.Id == shop.Id && s.LastAttemptUtc == shop.LastAttemptUtc)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastAttemptUtc, now), ct) == 1;
                if (!isMine) continue;
                var result = await _sync.StartAsync(new LoyverseSyncJob { TenantId = shop.TenantId, UtcOffsetMinutes = UtcOffsetMinutes, Automatic = true }, ct);
                if (result != LoyverseSyncService.StartResult.NoToken) continue;
                _logger.LogWarning("The saved Loyverse token of business {Tenant} can't be decrypted any more, so its sync can't run by itself", shop.TenantId);
                await _sync.SaveErrorAsync(shop.TenantId, "The saved access token can't be read any more. Paste it again.");
            }
        }
    }
}
