using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Loyverse;
using Mercurius.Shared.Adjustments;
using Mercurius.Shared.Notifications;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Services.Notifications
{
    /// <summary>
    /// What the bell in the top bar lists for one person: what waits for them, and the answers to what they asked for. It is worked out from the
    /// records each time, so there is nothing to store or clean up, and what someone else has dealt with is gone from every bell. Open apps ask
    /// every two minutes: only what the person's permissions allow is looked up, and most of the staff have nothing to look up.
    /// </summary>
    public sealed class Bell
    {
        private static readonly TimeSpan LowStockAge = TimeSpan.FromMinutes(15);
        // Such an order can't be cancelled, only approved, so one that was forgotten would ring for good.
        private static readonly TimeSpan OrdersWait = TimeSpan.FromDays(30);
        private static readonly TimeSpan AnswersStay = TimeSpan.FromDays(3);
        private static readonly TimeSpan SyncMayFailFor = TimeSpan.FromHours(1);
        private const int MostListed = 100;

        private readonly IUnitOfWork _unitOfWork;
        private readonly IMemoryCache _cache;

        public Bell(IUnitOfWork unitOfWork, IMemoryCache cache)
        {
            _unitOfWork = unitOfWork;
            _cache = cache;
        }

        /// <param name="fresh">The person opened the bell: count what is running low again as well, instead of using the last count.</param>
        public async Task<NotificationsDto> GetAsync(ClaimsPrincipal user, bool fresh, CancellationToken ct)
        {
            bool Can(string permission) => user.HasClaim(MercuriusClaimTypes.AccessPages, permission);
            var list = new NotificationsDto();
            void Add(NotificationDto? item) { if (item != null) list.Items.Add(item); }

            if (Can(P.ADJUSTMENTS_APPROVE)) Add(await StockChangesToApproveAsync(_unitOfWork, ct));
            if (Can(P.STOCK_COUNT_APPROVE)) list.Items.AddRange(await StockCountsToApproveAsync(ct));
            if (Can(P.PURCHASE_ORDERS_APPROVE)) Add(await PurchaseOrdersToApproveAsync(ct));
            if (Can(P.CONFIG_LOYVERSE_SYNC) || Can(P.HOME_PAGE))
            {
                var sync = await _unitOfWork.Query<IntegrationSetting>().Where(s => s.Provider == LoyverseSyncService.Provider)
                    .Select(s => new { s.LastSyncUtc, s.LastAttemptUtc, s.LastError }).FirstOrDefaultAsync(ct);
                list.LoyverseSyncedUtc = sync?.LastSyncUtc;
                // One that failed once usually works the next time.
                if (Can(P.CONFIG_LOYVERSE_SYNC) && sync?.LastError != null && !(sync.LastSyncUtc > DateTime.UtcNow - SyncMayFailFor))
                    Add(new NotificationDto { Icon = "bi-arrow-repeat", Title = "The Loyverse sync isn't working", Text = sync.LastError, Link = "loyverse-sync", Count = 1, AtUtc = sync.LastAttemptUtc });
            }
            if (Can(P.ADJUSTMENTS_REQUEST) && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var me)) list.Items.AddRange(await AnswersAsync(me, ct));
            if (Can(P.PURCHASE_ORDERS_CREATE)) Add(await LowStockAsync(user.FindFirstValue(MercuriusClaimTypes.TenantId), fresh, ct));
            return list;
        }

        /// <summary>The stock changes that wait for approval, in one line. The notification on an approver's phone says the same.</summary>
        internal static async Task<NotificationDto?> StockChangesToApproveAsync(IUnitOfWork unitOfWork, CancellationToken ct)
        {
            var waiting = await unitOfWork.Query<StockChange>().Where(c => c.Status == StockChangeStatus.Waiting)
                .OrderByDescending(c => c.RequestedAt).ThenByDescending(c => c.Id).Take(MostListed)
                .Select(c => new { c.RequestedBy, c.RequestedAt, c.Difference, c.Note, Item = c.Product.Name, Stock = c.Product.CurrentStock, Reason = c.Reason.Name }).ToListAsync(ct);
            if (waiting.Count == 0) return null;
            var people = StaffNames.Of(unitOfWork, waiting.Select(c => c.RequestedBy));
            var last = waiting[0];
            var what = waiting.Count > 1 ? Names(waiting.Select(c => c.Item))
                : $"{last.Item}, {last.Stock:0.##} to {last.Stock + last.Difference:0.##}. {last.Reason}{(last.Note == null ? null : ": " + last.Note)}";
            return new NotificationDto
            {
                Icon = "bi-check2-square",
                Title = waiting.Count == 1 ? "Stock change to approve" : $"{waiting.Count} stock changes to approve",
                Text = $"{Names(waiting.Select(c => people.GetValueOrDefault(c.RequestedBy, "Someone")))}: {what}",
                Link = "stock-approvals",
                Count = waiting.Count,
                AtUtc = last.RequestedAt
            };
        }

        private async Task<List<NotificationDto>> StockCountsToApproveAsync(CancellationToken ct)
        {
            var sheets = await _unitOfWork.Query<StockCountSheet>().Where(s => s.Status == StockCountSheet.Submitted).OrderBy(s => s.Period)
                .Select(s => new { s.Period, s.SubmittedAt, s.SubmittedBy }).ToListAsync(ct);
            if (sheets.Count == 0) return new();
            var people = StaffNames.Of(_unitOfWork, sheets.Select(s => s.SubmittedBy ?? Guid.Empty));
            return sheets.Select(s => new NotificationDto
            {
                Icon = "bi-clipboard-check",
                Title = "Stock count to approve",
                Text = $"{DateTime.ParseExact(s.Period, "yyyy-MM", null):MMMM yyyy}, submitted by {people.GetValueOrDefault(s.SubmittedBy ?? Guid.Empty, "someone")}",
                Link = $"stock-count?month={s.Period}",
                Count = 1,
                AtUtc = s.SubmittedAt
            }).ToList();
        }

        private async Task<NotificationDto?> PurchaseOrdersToApproveAsync(CancellationToken ct)
        {
            var since = DateTime.UtcNow - OrdersWait;
            var orders = await _unitOfWork.Query<PurchaseOrder>().Where(o => o.IsActive && o.Status == "PendingApproval" && o.OrderDate >= since)
                .OrderByDescending(o => o.OrderDate).Take(MostListed).Select(o => new { o.Id, o.OrderNumber, o.OrderDate, Supplier = o.Supplier.Name }).ToListAsync(ct);
            if (orders.Count == 0) return null;
            var last = orders[0];
            return new NotificationDto
            {
                Icon = "bi-clipboard-plus",
                Title = orders.Count == 1 ? "Purchase order to approve" : $"{orders.Count} purchase orders to approve",
                Text = orders.Count == 1 ? $"{last.Supplier}, {last.OrderNumber}" : Names(orders.Select(o => o.Supplier)),
                Link = orders.Count == 1 ? $"purchase-orders/{last.Id}" : "purchase-orders",
                Count = orders.Count,
                AtUtc = last.OrderDate
            };
        }

        private async Task<List<NotificationDto>> AnswersAsync(Guid me, CancellationToken ct)
        {
            var since = DateTime.UtcNow - AnswersStay;
            var answers = await _unitOfWork.Query<StockChange>()
                .Where(c => c.RequestedBy == me && c.DecidedAt >= since && (c.Status == StockChangeStatus.Approved || c.Status == StockChangeStatus.Declined))
                .OrderByDescending(c => c.DecidedAt).Take(5).Select(c => new { c.Status, c.DecidedAt, c.DecisionNote, c.Difference, Item = c.Product.Name }).ToListAsync(ct);
            return answers.Select(c => new NotificationDto
            {
                Icon = c.Status == StockChangeStatus.Approved ? "bi-check-circle" : "bi-x-circle",
                Title = $"Your stock change was {c.Status.ToLowerInvariant()}",
                Text = $"{c.Item}, {c.Difference:+0.##;-0.##}{(c.DecisionNote == null ? null : ". " + c.DecisionNote)}",
                Link = "stock-approvals",
                Count = 1,
                AtUtc = c.DecidedAt,
                IsAnswer = true
            }).ToList();
        }

        private async Task<NotificationDto?> LowStockAsync(string? business, bool fresh, CancellationToken ct)
        {
            var key = $"bell-low-stock:{business}";
            if (fresh || !_cache.TryGetValue(key, out List<string>? low))
                low = _cache.Set(key, (await LowStockItems.GetAsync(_unitOfWork, seesCost: false, LowStock.DefaultSoldOutMonths, ct)).ConvertAll(i => i.ProductName), LowStockAge);
            return low is not { Count: > 0 } ? null : new NotificationDto
            {
                Icon = "bi-box-seam",
                Title = low.Count == 1 ? "1 item is running low" : $"{low.Count:N0} items are running low",
                Text = Names(low),
                Link = "purchase-orders/new?lowStock=true"
            };
        }

        /// <summary>"A", "A and B", "A, B and 3 more".</summary>
        internal static string Names(IEnumerable<string?> names)
        {
            var all = names.Distinct().ToList();
            return all.Count <= 2 ? string.Join(" and ", all) : $"{all[0]}, {all[1]} and {all.Count - 2} more";
        }
    }
}
