using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Dashboard;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // The dashboard: every widget's figures in one response (scoped to the user's current branch),
    // plus the user's own widget layout.
    [ApiController]
    [Route("api/dashboard")]
    [Authorize(Policy = ModuleRegistry.Pages.HOME_PAGE)]
    public class DashboardApiController : ControllerBase
    {
        private const int FullWidth = 12;
        private const int HalfWidth = 6;

        // Which permission shows which widget. Expiry alerts had no permission of their own on the
        // classic dashboard (shown to everyone with dashboard access), and still don't.
        private static readonly (string Widget, string? Permission)[] Widgets =
        {
            (DashboardWidgets.Shortcuts, ModuleRegistry.Pages.CLIENT_DASHBOARD_ShortcutWidget),
            (DashboardWidgets.MonthlyTarget, ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlyTargetWidget),
            (DashboardWidgets.DailySales, ModuleRegistry.Pages.CLIENT_DASHBOARD_DailySalesWidget),
            (DashboardWidgets.PreviousMonthSales, ModuleRegistry.Pages.CLIENT_DASHBOARD_PreviousMonthSalesWidget),
            // Same figures as the daily sales widget, so the same permission.
            (DashboardWidgets.DailySalesTrend, ModuleRegistry.Pages.CLIENT_DASHBOARD_DailySalesWidget),
            (DashboardWidgets.MonthlyNewCustomers, ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlyNewCustomers),
            (DashboardWidgets.ItemsSoldToday, ModuleRegistry.Pages.CLIENT_DASHBOARD_ItemsSoldTodayWidget),
            (DashboardWidgets.StockWarning, ModuleRegistry.Pages.CLIENT_DASHBOARD_StockWarningWidget),
            (DashboardWidgets.ExpiryAlerts, null),
            // No data of its own here: the widget reads api/admin/loyverse, which needs the same permission.
            (DashboardWidgets.LoyverseSync, ModuleRegistry.Pages.CONFIG_LOYVERSE_SYNC),
            // Reads api/purchase-orders itself.
            (DashboardWidgets.QuickOrder, ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE),
            // Reads api/gcash itself.
            (DashboardWidgets.Cash, ModuleRegistry.Pages.GCASH)
        };

        private readonly IUnitOfWork _unitOfWork;

        public DashboardApiController(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        // utcOffsetMinutes: the viewer's offset from UTC (e.g. 480 for UTC+8). Sale and customer
        // dates are stored in UTC, so "today" and "this month" are the viewer's calendar day and
        // month turned into UTC ranges — not the server's own clock, which may sit in another zone.
        [HttpGet]
        public async Task<ActionResult<DashboardDto>> Get(int? utcOffsetMinutes = null, CancellationToken ct = default)
        {
            var visible = Widgets
                .Where(w => w.Permission == null || User.HasClaim(MercuriusClaimTypes.AccessPages, w.Permission))
                .Select(w => w.Widget)
                .ToHashSet();
            if (!(await Mercurius.Services.TenantBusiness.OfAsync(_unitOfWork, User, ct)).TracksExpiry) visible.Remove(DashboardWidgets.ExpiryAlerts);
            var dto = new DashboardDto { VisibleWidgets = Widgets.Select(w => w.Widget).Where(visible.Contains).ToList() };

            var locationId = await Mercurius.Services.CurrentLocation.GetIdAsync(_unitOfWork, User);
            var offset = TimeSpan.FromMinutes(Math.Clamp(
                utcOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes, -14 * 60, 14 * 60));
            var localToday = (DateTime.UtcNow + offset).Date;
            DateTime Utc(DateTime localMidnight) => DateTime.SpecifyKind(localMidnight - offset, DateTimeKind.Utc);
            var today = Utc(localToday);
            var dayEnd = Utc(localToday.AddDays(1)).AddTicks(-1);
            var firstOfThisMonthLocal = new DateTime(localToday.Year, localToday.Month, 1);
            var firstOfThisMonth = Utc(firstOfThisMonthLocal);
            var lastTickThisMonth = Utc(firstOfThisMonthLocal.AddMonths(1)).AddTicks(-1);
            var firstOfLastMonth = Utc(firstOfThisMonthLocal.AddMonths(-1));
            var lastTickLastMonth = firstOfThisMonth.AddTicks(-1);

            if (visible.Contains(DashboardWidgets.DailySales) || visible.Contains(DashboardWidgets.PreviousMonthSales)
                || visible.Contains(DashboardWidgets.DailySalesTrend))
            {
                var targets = (await _unitOfWork.Repository<LocationSetting>().FindAsync(
                    t => t.LocationId == locationId
                      && (t.SettingCode == LocationSettingKeys.DailySalesTargetAmount || t.SettingCode == LocationSettingKeys.MonthlySalesTargetAmount), ct))
                    .ToList();
                decimal? Target(string code) => LocationTargets.Parse(targets.FirstOrDefault(t => t.SettingCode == code)?.SettingValue);
                if (visible.Contains(DashboardWidgets.DailySales) || visible.Contains(DashboardWidgets.DailySalesTrend)) dto.DailySalesTargetAmount = Target(LocationSettingKeys.DailySalesTargetAmount);
                if (visible.Contains(DashboardWidgets.PreviousMonthSales)) dto.MonthlySalesTargetAmount = Target(LocationSettingKeys.MonthlySalesTargetAmount);
            }

            // Today / this month / last month revenue (the sales overview, and what the targets measure), and today's profit.
            if (visible.Contains(DashboardWidgets.MonthlyTarget) || visible.Contains(DashboardWidgets.DailySales) || visible.Contains(DashboardWidgets.PreviousMonthSales))
            {
                var invoices = _unitOfWork.Query<Invoice>()
                    .Where(i => i.StatusId != (int)StatusCollection.InvoiceStatus.Deleted
                             && i.LocationId == locationId
                             && i.InvoiceDate >= firstOfLastMonth && i.InvoiceDate <= lastTickThisMonth)
                    .ToList();
                var invoiceIds = invoices.Select(i => i.Id).ToHashSet();
                var items = invoiceIds.Count == 0 ? new List<InvoiceItem>() : SaleLines().Where(ii => invoiceIds.Contains(ii.InvoiceId)).ToList();
                var itemsByInvoice = items.GroupBy(ii => ii.InvoiceId).ToDictionary(g => g.Key, g => g.ToList());

                decimal SumLineTotal(IEnumerable<InvoiceItem> lines) =>
                    lines.Sum(x => x.CustomTotalPrice ?? x.SalePrice * x.Quantity);
                decimal SumCost(IEnumerable<InvoiceItem> lines) => lines.Sum(x => x.CostPrice * x.Quantity);
                IEnumerable<InvoiceItem> ItemsBetween(DateTime start, DateTime end) =>
                    invoices.Where(i => i.InvoiceDate >= start && i.InvoiceDate <= end)
                        .SelectMany(i => itemsByInvoice.TryGetValue(i.Id, out var l) ? l : Enumerable.Empty<InvoiceItem>());

                var todayItems = ItemsBetween(today, dayEnd).ToList();
                dto.TodaySales = SumLineTotal(todayItems);
                if (visible.Contains(DashboardWidgets.MonthlyTarget) && User.HasClaim(MercuriusClaimTypes.AccessPages, ModuleRegistry.Pages.PRODUCTS_INDEX_SHOW_COST))
                {
                    dto.TodayProfit = dto.TodaySales - SumCost(todayItems);
                }
                dto.ThisMonthSales = SumLineTotal(ItemsBetween(firstOfThisMonth, lastTickThisMonth));
                dto.PreviousMonthSales = SumLineTotal(ItemsBetween(firstOfLastMonth, lastTickLastMonth));
            }

            if (visible.Contains(DashboardWidgets.DailySalesTrend))
            {
                // Last 30 local days, today included. Same sales figure as "Today's sales".
                var firstDayLocal = localToday.AddDays(-29);
                var from = Utc(firstDayLocal);
                var trendInvoices = _unitOfWork.Query<Invoice>()
                    .Where(i => i.StatusId != (int)StatusCollection.InvoiceStatus.Deleted
                             && i.LocationId == locationId
                             && i.InvoiceDate >= from && i.InvoiceDate <= dayEnd)
                    .Select(i => new { i.Id, i.InvoiceDate })
                    .ToList();
                var trendIds = trendInvoices.Select(i => i.Id).ToList();
                var lineTotals = trendIds.Count == 0 ? new List<(int InvoiceId, decimal Total)>()
                    : SaleLines().Where(ii => trendIds.Contains(ii.InvoiceId))
                        .Select(ii => new { ii.InvoiceId, ii.CustomTotalPrice, ii.SalePrice, ii.Quantity })
                        .ToList()
                        .Select(x => (InvoiceId: x.InvoiceId, Total: x.CustomTotalPrice ?? x.SalePrice * x.Quantity))
                        .ToList();
                var dayOf = trendInvoices.ToDictionary(i => i.Id, i => (i.InvoiceDate + offset).Date);
                var byDay = lineTotals.GroupBy(l => dayOf[l.InvoiceId]).ToDictionary(g => g.Key, g => g.Sum(l => l.Total));
                dto.DailySalesTrend = Enumerable.Range(0, 30)
                    .Select(d => firstDayLocal.AddDays(d))
                    .Select(day => new DailySalesPointDto { Date = day, Amount = byDay.TryGetValue(day, out var amount) ? amount : 0 })
                    .ToList();
            }

            Dictionary<int, Product>? products = null;
            async Task<Dictionary<int, Product>> ProductsAsync() =>
                products ??= (await _unitOfWork.Repository<Product>().GetAllAsync(ct)).ToDictionary(p => p.Id);

            if (visible.Contains(DashboardWidgets.ItemsSoldToday))
            {
                var todaysInvoiceIds = (await _unitOfWork.Repository<Invoice>().FindAsync(
                    i => i.StatusId != (int)StatusCollection.InvoiceStatus.Deleted && i.InvoiceDate >= today && i.InvoiceDate <= dayEnd
                      && i.LocationId == locationId, ct))
                    .Select(i => i.Id).ToHashSet();
                var soldItems = todaysInvoiceIds.Count == 0 ? new List<InvoiceItem>()
                    : SaleLines().Where(ii => todaysInvoiceIds.Contains(ii.InvoiceId)).ToList();
                var byId = await ProductsAsync();
                dto.ItemsSoldToday = soldItems
                    .GroupBy(ii => ii.ProductId)
                    .Select(g => new SoldItemDto
                    {
                        ProductName = byId.TryGetValue(g.Key, out var p) ? p.Name ?? string.Empty : string.Empty,
                        ProductCode = byId.TryGetValue(g.Key, out var p2) ? p2.ProductCode ?? string.Empty : string.Empty,
                        Quantity = g.Sum(ii => ii.Quantity)
                    })
                    .OrderByDescending(s => s.Quantity)
                    .ToList();
                dto.ItemsSoldTodayTotal = (int)soldItems.Sum(i => i.Quantity);
            }

            if (visible.Contains(DashboardWidgets.MonthlyNewCustomers))
            {
                dto.NewCustomersThisMonth = await _unitOfWork.Repository<Customer>().CountAsync(
                    c => c.CreatedDate >= firstOfThisMonth && c.CreatedDate <= lastTickThisMonth, ct);
            }

            if (visible.Contains(DashboardWidgets.StockWarning))
            {
                // What "Order low stock" below it opens. The lowest numbers alone would be items that never had any stock, and brands that sold
                // out while there is enough of another one.
                var low = await LowStockItems.GetAsync(_unitOfWork, seesCost: false, LowStock.DefaultSoldOutMonths, ct);
                dto.SoldOutItems = low.Count(LowStock.IsSoldOut);
                dto.RunningLowItems = low.Count - dto.SoldOutItems;
                dto.LowestStockItems = LowStock.MostUrgent(low, 10).ConvertAll(i => new StockItemDto
                {
                    ProductCode = i.ProductCode,
                    Name = i.GenericName ?? i.ProductName,
                    Brands = i.Brands.Select(b => string.IsNullOrEmpty(b.BrandName) ? "no brand" : b.BrandName).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    CurrentStock = i.Stock,
                    LowStockCount = i.Warning,
                    Sold = i.Sold,
                    SoldOutUtc = i.SoldOutUtc
                });
                dto.TotalStockItems = await _unitOfWork.Repository<Product>().CountAsync(p => p.IsActive && (p.GCashKind == null || p.GCashKind == 0), ct);
            }

            if (visible.Contains(DashboardWidgets.ExpiryAlerts))
            {
                var now = DateTime.UtcNow;
                var ninetyDays = now.AddDays(90);
                var batches = (await _unitOfWork.Repository<MedicineBatch>().FindAsync(b => b.IsActive && b.ExpiryDate <= ninetyDays, ct)).ToList();
                var byId = await ProductsAsync();
                dto.ExpiredCount = batches.Count(b => b.ExpiryDate < now);
                dto.ExpiringWithin30Days = batches.Count(b => b.ExpiryDate >= now && b.ExpiryDate <= now.AddDays(30));
                dto.ExpiringWithin90Days = batches.Count(b => b.ExpiryDate > now.AddDays(30) && b.ExpiryDate <= ninetyDays);
                dto.ExpiringItems = batches.OrderBy(b => b.ExpiryDate).Take(10)
                    .Select(b => new ExpiryItemDto
                    {
                        ProductName = byId.TryGetValue(b.ProductId, out var p) ? p.Name ?? string.Empty : "Unknown",
                        BatchNumber = b.BatchNumber,
                        ExpiryDate = b.ExpiryDate,
                        RemainingQuantity = b.RemainingQuantity
                    }).ToList();
            }

            return Ok(dto);
        }

        // One day of sales at the current branch (the "Sales overview" widget's back/forward arrows):
        // receipts, net sales (after discounts, less refunds made that day, as Loyverse counts them),
        // profit for users who may see cost, sales by hour and what sold. date = the viewer's local
        // day (yyyy-MM-dd, default today); the day before is returned too, for comparison.
        [HttpGet("day")]
        [Authorize(Policy = ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlyTargetWidget)]
        public async Task<ActionResult<DaySalesSummaryDto>> GetDay(DateTime? date = null, string period = "day", int? utcOffsetMinutes = null, CancellationToken ct = default)
        {
            var locationId = await Mercurius.Services.CurrentLocation.GetIdAsync(_unitOfWork, User);
            var offset = TimeSpan.FromMinutes(Math.Clamp(
                utcOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes, -14 * 60, 14 * 60));
            var localToday = (DateTime.UtcNow + offset).Date;
            period = period?.ToLowerInvariant() is "week" or "month" or "year" ? period.ToLowerInvariant() : "day";
            var day = date?.Date ?? localToday;
            if (day > localToday) day = localToday;
            var periodStart = period switch
            {
                "week" => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
                "month" => new DateTime(day.Year, day.Month, 1),
                "year" => new DateTime(day.Year, 1, 1),
                _ => day
            };
            var periodEnd = period switch
            {
                "week" => periodStart.AddDays(7),
                "month" => periodStart.AddMonths(1),
                "year" => periodStart.AddYears(1),
                _ => periodStart.AddDays(1)
            };
            var previousStart = period switch
            {
                "week" => periodStart.AddDays(-7),
                "month" => periodStart.AddMonths(-1),
                "year" => periodStart.AddYears(-1),
                _ => periodStart.AddDays(-1)
            };
            var currentEnd = periodEnd > localToday.AddDays(1) ? localToday.AddDays(1) : periodEnd;
            DateTime Utc(DateTime localMidnight) => DateTime.SpecifyKind(localMidnight - offset, DateTimeKind.Utc);

            var showCost = User.HasClaim(MercuriusClaimTypes.AccessPages, ModuleRegistry.Pages.PRODUCTS_INDEX_SHOW_COST);
            var showItems = User.HasClaim(MercuriusClaimTypes.AccessPages, ModuleRegistry.Pages.CLIENT_DASHBOARD_ItemsSoldTodayWidget);

            var rangeStart = Utc(previousStart);
            var rangeEnd = Utc(currentEnd).AddTicks(-1);
            var chosenStart = Utc(periodStart);

            var sales = _unitOfWork.Query<Invoice>()
                .Where(i => i.StatusId != (int)StatusCollection.InvoiceStatus.Deleted
                         && i.LocationId == locationId
                         && i.InvoiceDate >= rangeStart && i.InvoiceDate <= rangeEnd)
                .Select(i => new { i.Id, i.InvoiceDate })
                .ToList();
            var saleIds = sales.Select(s => s.Id).ToList();
            var saleLines = saleIds.Count == 0 ? new List<DayLine>()
                : SaleLines().Where(ii => saleIds.Contains(ii.InvoiceId))
                    .Select(ii => new DayLine(ii.Id, ii.InvoiceId, ii.ProductId, ii.Quantity, ii.SalePrice, ii.CustomTotalPrice, ii.CostPrice))
                    .ToList();

            // Refunds made in the two days, of sales at this branch (whenever those sales were).
            var refunds = (from r in _unitOfWork.Query<InvoiceItemRefund>()
                           join header in _unitOfWork.Query<InvoiceRefund>() on r.InvoiceRefundId equals header.Id
                           join inv in _unitOfWork.Query<Invoice>() on r.InvoiceId equals inv.Id
                           join line in SaleLines() on r.InvoiceItemId equals line.Id
                           where header.IsActive && inv.LocationId == locationId
                              && header.DateRefunded >= rangeStart && header.DateRefunded <= rangeEnd
                           select new { header.DateRefunded, r.Quantity, Line = new DayLine(line.Id, line.InvoiceId, line.ProductId, line.Quantity, line.SalePrice, line.CustomTotalPrice, line.CostPrice) })
                .ToList();

            var saleDate = sales.ToDictionary(s => s.Id, s => s.InvoiceDate);
            bool OnChosenPeriod(DateTime utc) => utc >= chosenStart;

            DayFiguresDto Figures(bool chosenDay)
            {
                var lines = saleLines.Where(l => OnChosenPeriod(saleDate[l.InvoiceId]) == chosenDay).ToList();
                var refs = refunds.Where(r => OnChosenPeriod(r.DateRefunded) == chosenDay).ToList();
                var figures = new DayFiguresDto
                {
                    Receipts = sales.Count(s => OnChosenPeriod(s.InvoiceDate) == chosenDay),
                    GrossSales = lines.Sum(l => l.Total),
                    Refunds = refs.Sum(r => RefundValue(r.Line, r.Quantity)),
                };
                if (showCost)
                {
                    var cost = lines.Sum(l => l.CostPrice * l.Quantity) - refs.Sum(r => r.Line.CostPrice * r.Quantity);
                    figures.Profit = figures.NetSales - cost;
                }
                return figures;
            }

            var dto = new DaySalesSummaryDto
            {
                Date = day,
                PeriodStart = periodStart,
                PeriodEnd = currentEnd.AddDays(-1),
                IsToday = day == localToday && period == "day",
                Period = period,
                Day = Figures(true),
                PreviousDay = Figures(false),
                ItemsIncluded = showItems
            };

            var bucketCount = period switch { "day" => 24, "year" => 12, "month" => DateTime.DaysInMonth(day.Year, day.Month), _ => 7 };
            var buckets = new decimal[bucketCount];
            int Bucket(DateTime utc)
            {
                var local = utc + offset;
                return period switch
                {
                    "day" => local.Hour,
                    "year" => local.Month - 1,
                    "month" => local.Day - 1,
                    _ => ((int)local.DayOfWeek + 6) % 7
                };
            }
            foreach (var l in saleLines.Where(l => OnChosenPeriod(saleDate[l.InvoiceId]))) buckets[Bucket(saleDate[l.InvoiceId])] += l.Total;
            foreach (var r in refunds.Where(r => OnChosenPeriod(r.DateRefunded))) buckets[Bucket(r.DateRefunded)] -= RefundValue(r.Line, r.Quantity);
            dto.Hourly = buckets.ToList();
            dto.BucketLabels = period switch
            {
                "day" => Enumerable.Range(0, 24).Select(h => h.ToString()).ToList(),
                "year" => Enumerable.Range(1, 12).Select(m => new DateTime(day.Year, m, 1).ToString("MMM")).ToList(),
                "month" => Enumerable.Range(1, bucketCount).Select(d => d.ToString()).ToList(),
                _ => Enumerable.Range(0, 7).Select(d => periodStart.AddDays(d).ToString("ddd")).ToList()
            };

            if (showItems)
            {
                var dayLines = saleLines.Where(l => OnChosenPeriod(saleDate[l.InvoiceId])).ToList();
                var productIds = dayLines.Select(l => l.ProductId).Distinct().ToList();
                var names = productIds.Count == 0 ? new Dictionary<int, string>()
                    : _unitOfWork.Query<Product>().Where(p => productIds.Contains(p.Id))
                        .Select(p => new { p.Id, p.Name }).ToList()
                        .ToDictionary(p => p.Id, p => p.Name ?? string.Empty);
                dto.Items = dayLines.GroupBy(l => l.ProductId)
                    .Select(g => new DayItemDto
                    {
                        ProductId = g.Key,
                        Name = names.GetValueOrDefault(g.Key, "Unknown item"),
                        Quantity = g.Sum(l => l.Quantity),
                        Amount = g.Sum(l => l.Total)
                    })
                    .OrderByDescending(i => i.Amount).ThenBy(i => i.Name)
                    .ToList();
            }

            return Ok(dto);
        }

        // Lines that count as sales: not the money passed on in a GCash cash-in or cash-out (its fee does count).
        private IQueryable<InvoiceItem> SaleLines() => GCashLedger.SaleLines(_unitOfWork);

        // What a refunded quantity of a sale line was worth: the line's charged price per unit.
        private static decimal RefundValue(DayLine line, decimal quantity) =>
            line.Quantity == 0 ? 0 : Math.Round(line.Total / line.Quantity * quantity, 2);

        private sealed record DayLine(int Id, int InvoiceId, int ProductId, decimal Quantity, decimal SalePrice, decimal? CustomTotalPrice, decimal CostPrice)
        {
            // Same rule as the rest of the dashboard: a discounted line keeps what was charged.
            public decimal Total => CustomTotalPrice ?? SalePrice * Quantity;
        }

        // The user's own arrangement of their dashboard. Stored in UserDashboardLayout (the classic
        // dashboard's grid table): Y = order, Width = 12 (full) or 6 (half), IsActive = shown.
        [HttpGet("layout")]
        public async Task<ActionResult<List<DashboardWidgetLayoutDto>>> GetLayout(CancellationToken ct = default)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var saved = await _unitOfWork.Repository<UserDashboardLayout>().FindAsync(l => l.UserId == userId, ct);
            var ordered = CurrentRows(saved).OrderBy(l => l.Y).ThenBy(l => l.X).ToList();
            return Ok(ordered.Select((l, index) => new DashboardWidgetLayoutDto
            {
                WidgetId = l.WidgetId,
                Order = index,
                FullWidth = l.Width >= FullWidth,
                Hidden = !l.IsActive
            }).ToList());
        }

        [HttpPut("layout")]
        public async Task<IActionResult> SaveLayout(List<DashboardWidgetLayoutDto> layout, CancellationToken ct = default)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var known = Widgets.Select(w => w.Widget).ToHashSet();
            var repo = _unitOfWork.Repository<UserDashboardLayout>();
            // Each widget's row is updated in place, never deleted and added again: a repository delete
            // only sets IsActive = false, which in this table means "hidden by the user".
            var rows = CurrentRows(await repo.FindAsync(l => l.UserId == userId, ct)).ToDictionary(l => l.WidgetId);
            foreach (var item in layout.Where(l => known.Contains(l.WidgetId)).DistinctBy(l => l.WidgetId))
            {
                var isNew = !rows.TryGetValue(item.WidgetId, out var row);
                row ??= new UserDashboardLayout { UserId = userId, WidgetId = item.WidgetId };
                row.X = 0;
                row.Y = item.Order;
                row.Width = item.FullWidth ? FullWidth : HalfWidth;
                row.Height = 1;
                row.IsActive = !item.Hidden;
                if (isNew) await repo.AddAsync(row, ct);
                else await repo.UpdateAsync(row, ct);
            }
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok();
        }

        // One row per widget. Until 2026-12 every save left the previous save's rows behind with
        // IsActive = false, so a widget can have several; an active one is always from the latest save.
        private static IEnumerable<UserDashboardLayout> CurrentRows(IEnumerable<UserDashboardLayout> saved) =>
            saved.GroupBy(l => l.WidgetId).Select(g => g.OrderByDescending(l => l.IsActive).ThenBy(l => l.Id).First());
    }
}
