using System.Threading.Channels;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Services.Notifications
{
    /// <summary>
    /// Tells approvers on their phones that a stock change waits for them. In the background, so whoever asked never waits for it: the first at
    /// once, and those that follow within a few minutes together, because someone correcting a shelf enters ten in a row. An alert says everything
    /// that waits at that moment, as the bell does, and there is none when someone already dealt with it.
    /// </summary>
    public sealed class StockChangeAlerts : BackgroundService
    {
        private readonly Channel<int> _asked = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });
        private readonly AlertTimes _times;
        private readonly PushClient _push;
        private readonly TenantStatus _tenants;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<StockChangeAlerts> _logger;

        public StockChangeAlerts(PushClient push, TenantStatus tenants, IServiceScopeFactory scopes, IConfiguration config, ILogger<StockChangeAlerts> logger)
        {
            _push = push;
            _tenants = tenants;
            _scopes = scopes;
            _logger = logger;
            _times = new AlertTimes(TimeSpan.FromSeconds(config.GetValue("Notifications:TogetherSeconds", 300)));
        }

        /// <summary>A stock change of this business now waits for approval. Returns at once.</summary>
        public void Asked(int business) => _asked.Writer.TryWrite(business);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (true)
            {
                try
                {
                    using var untilDue = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    if (_times.Next is DateTime next) untilDue.CancelAfter(next > DateTime.UtcNow ? next - DateTime.UtcNow : TimeSpan.Zero);
                    await _asked.Reader.WaitToReadAsync(untilDue.Token);
                }
                catch (OperationCanceledException)
                {
                    // One is due, or Mercurius is stopping.
                }
                while (_asked.Reader.TryRead(out var business)) _times.Asked(business, DateTime.UtcNow);

                // The site stops when nobody uses it: what still waited to go out together goes out now.
                var isStopping = stoppingToken.IsCancellationRequested;
                foreach (var business in _times.Take(isStopping ? DateTime.MaxValue : DateTime.UtcNow))
                {
                    try
                    {
                        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                        await SendAsync(business, limit.Token);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "The phone notification about stock changes of business {Tenant} couldn't be sent", business);
                    }
                }
                if (isStopping) return;
            }
        }

        private async Task SendAsync(int business, CancellationToken ct)
        {
            if (!await _tenants.IsActiveAsync(business)) return;
            using var scope = _scopes.CreateScope();
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantScopeOverride>().UseTenant(business);
            var db = scope.ServiceProvider.GetRequiredService<MercuriusDbContext>();
            var devices = await db.NotificationDevices.AsNoTracking().ToListAsync(ct);
            if (devices.Count == 0) return;
            if (await Bell.StockChangesToApproveAsync(scope.ServiceProvider.GetRequiredService<IUnitOfWork>(), ct) is not { } alert) return;

            var users = scope.ServiceProvider.GetRequiredService<UserManager<MercuriusUser>>();
            var permissions = scope.ServiceProvider.GetRequiredService<UserPermissions>();
            var gone = new List<int>();
            var approvers = new List<NotificationDevice>();
            foreach (var person in devices.GroupBy(d => d.UserId))
            {
                // Signed out by a new password, or no longer with the business: that device has to be registered again before it gets anything.
                var user = await users.FindByIdAsync(person.Key);
                gone.AddRange(person.Where(d => user is not { IsActive: true } || user.SecurityStamp != d.SecurityStamp).Select(d => d.Id));
                if ((await permissions.GetAsync(person.Key)).Contains(P.ADJUSTMENTS_APPROVE)) approvers.AddRange(person.Where(d => !gone.Contains(d.Id)));
            }

            var results = await Task.WhenAll(approvers.Select(d => _push.SendAsync(d, alert, ct)));
            gone.AddRange(approvers.Where((_, i) => results[i] == PushClient.Result.DeviceGone).Select(d => d.Id));
            if (gone.Count > 0) await db.NotificationDevices.Where(d => gone.Contains(d.Id)).ExecuteDeleteAsync(ct);
            _logger.LogInformation("Phone notification of business {Tenant}, \"{Title}\": {Delivered} of {Devices} devices reached, {Gone} forgotten",
                business, alert.Title, results.Count(r => r == PushClient.Result.Delivered), approvers.Count, gone.Count);
        }
    }

    /// <summary>When a business's approvers are told: at once, unless they were told a moment ago.</summary>
    internal sealed class AlertTimes
    {
        private readonly TimeSpan _together;
        private readonly Dictionary<int, DateTime> _due = new();
        private readonly Dictionary<int, DateTime> _told = new();

        public AlertTimes(TimeSpan together) => _together = together;

        public DateTime? Next => _due.Count == 0 ? null : _due.Values.Min();

        public void Asked(int business, DateTime now)
        {
            var free = _told.TryGetValue(business, out var told) ? told + _together : now;
            _due.TryAdd(business, free > now ? free : now);
        }

        /// <summary>The businesses whose time has come.</summary>
        public List<int> Take(DateTime now)
        {
            var ready = _due.Where(d => d.Value <= now).Select(d => d.Key).ToList();
            foreach (var business in ready)
            {
                _due.Remove(business);
                _told[business] = now;
            }
            return ready;
        }
    }
}
