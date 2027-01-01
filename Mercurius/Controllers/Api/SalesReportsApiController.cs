using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Products;
using Mercurius.Shared.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // An item's History tab and the sales reports. All read-only GETs: they work offline from the service
    // worker's saved copy once opened online.
    // Dates: from/to are calendar days (yyyy-MM-dd), both inclusive, in the viewer's time zone
    // (utcOffsetMinutes, e.g. 480 for Manila), like the Invoices list.
    [ApiController]
    [Authorize]
    public class SalesReportsApiController : ControllerBase
    {
        private readonly ProductHistoryService _history;
        private readonly SalesReports _reports;
        private readonly IUnitOfWork _unitOfWork;

        public SalesReportsApiController(ProductHistoryService history, SalesReports reports, IUnitOfWork unitOfWork)
        {
            _history = history;
            _reports = reports;
            _unitOfWork = unitOfWork;
        }

        private bool ShowCost => User.HasClaim(MercuriusClaimTypes.AccessPages, ModuleRegistry.Pages.PRODUCTS_INDEX_SHOW_COST);

        private int TenantId => int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var id) ? id : -1;

        // Sent with each report, so a saved copy opened offline still shows VAT.
        private async Task<decimal> VatRateAsync(CancellationToken ct) =>
            await _unitOfWork.Repository<Tenant>().GetByIdAsync(TenantId, ct) is { ShowVat: true } tenant ? tenant.VatRate : 0;

        internal static (DateTime? FromUtc, DateTime? ToUtcExclusive) Range(DateTime? from, DateTime? to, int? utcOffsetMinutes)
        {
            if (from.HasValue && to.HasValue && from.Value.Date > to.Value.Date) (from, to) = (to, from);
            var offset = TimeSpan.FromMinutes(Math.Clamp(
                utcOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes, -14 * 60, 14 * 60));
            DateTime? fromUtc = from.HasValue ? DateTime.SpecifyKind(from.Value.Date - offset, DateTimeKind.Utc) : null;
            DateTime? toUtc = to.HasValue ? DateTime.SpecifyKind(to.Value.Date.AddDays(1) - offset, DateTimeKind.Utc) : null;
            return (fromUtc, toUtc);
        }

        // kinds: comma-separated ProductHistoryKinds (empty = all). Newest first, skip/take paged.
        [HttpGet("api/products/{id:int}/history")]
        [Authorize(Policy = ModuleRegistry.Pages.PRODUCTS_INDEX)]
        public async Task<ActionResult<ProductHistoryDto>> History(int id, string? kinds = null, DateTime? from = null, DateTime? to = null,
            int? utcOffsetMinutes = null, int skip = 0, int take = 50, CancellationToken ct = default)
        {
            var (fromUtc, toUtc) = Range(from, to, utcOffsetMinutes);
            var kindSet = (kinds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(k => ProductHistoryKinds.All.Contains(k)).ToHashSet();
            var result = await _history.GetAsync(new ProductHistoryService.Request(id, TenantId, kindSet, fromUtc, toUtc,
                Math.Max(0, skip), Math.Clamp(take, 1, 200), ShowCost,
                (await TenantBusiness.OfAsync(_unitOfWork, User, ct)).TracksExpiry,
                OpensShipments: User.HasClaim(MercuriusClaimTypes.AccessPages, ModuleRegistry.Pages.SHIPMENT_VIEW)), ct);
            return result == null ? NotFound() : Ok(result);
        }

        [HttpGet("api/reports/item-sales")]
        [Authorize(Policy = ModuleRegistry.Pages.REPORT_SALES)]
        public async Task<ActionResult<ItemSalesReportDto>> ItemSales(int productId, DateTime from, DateTime to, int? utcOffsetMinutes = null,
            CancellationToken ct = default)
        {
            var (fromUtc, toUtc) = Range(from, to, utcOffsetMinutes);
            var result = await _reports.ItemSalesAsync(productId, fromUtc!.Value, toUtc!.Value, ShowCost, ct);
            if (result == null) return NotFound();
            result.VatRate = await VatRateAsync(ct);
            return Ok(result);
        }

        [HttpGet("api/reports/top-items")]
        [Authorize(Policy = ModuleRegistry.Pages.REPORT_SALES)]
        public async Task<ActionResult<TopItemsReportDto>> TopItems(DateTime from, DateTime to, int? utcOffsetMinutes = null,
            CancellationToken ct = default)
        {
            var (fromUtc, toUtc) = Range(from, to, utcOffsetMinutes);
            var result = await _reports.TopItemsAsync(fromUtc!.Value, toUtc!.Value, ShowCost, ct);
            result.VatRate = await VatRateAsync(ct);
            return Ok(result);
        }
    }
}
