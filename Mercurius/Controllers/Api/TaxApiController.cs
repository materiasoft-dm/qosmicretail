using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Settings → Tax: whether the sales reports show the VAT inside this business's prices, and its percentage.
    /// Online only, under /api/admin so the offline worker never saves it.
    /// </summary>
    [ApiController]
    [Route("api/admin/tax")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_TAX)]
    public class TaxApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;

        public TaxApiController(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        [HttpGet]
        public async Task<ActionResult<TaxSettingsDto>> Get(CancellationToken ct)
        {
            var tenant = await MyTenantAsync(ct);
            return tenant == null ? NotFound() : Ok(ToDto(tenant));
        }

        [HttpPut]
        public async Task<ActionResult<TaxSettingsDto>> Save(TaxSettingsDto request, CancellationToken ct)
        {
            if (Vat.Problem(request.VatRate) is { } problem) return BadRequest(new { error = problem });
            var tenant = await MyTenantAsync(ct);
            if (tenant == null) return NotFound();
            tenant.VatRate = request.VatRate!.Value;
            tenant.ShowVat = request.ShowVat;
            await _unitOfWork.Repository<Tenant>().UpdateAsync(tenant, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(ToDto(tenant));
        }

        private static TaxSettingsDto ToDto(Tenant tenant) => new() { VatRate = tenant.VatRate, ShowVat = tenant.ShowVat };

        // Tenants aren't query-filtered: only ever the signed-in user's own.
        private async Task<Tenant?> MyTenantAsync(CancellationToken ct) =>
            int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var id)
                ? await _unitOfWork.Repository<Tenant>().GetByIdAsync(id, ct)
                : null;
    }
}
