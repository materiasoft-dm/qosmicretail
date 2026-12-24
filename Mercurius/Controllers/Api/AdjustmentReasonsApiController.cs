using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Common;
using Mercurius.Shared.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    [ApiController]
    [Route("api/adjustment-reasons")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_ADJUSTMENT_REASONS)]
    public class AdjustmentReasonsApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        public AdjustmentReasonsApiController(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        [HttpGet]
        public ActionResult<ListResultDto<AdjustmentReasonDto>> Get(string? search = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var query = _unitOfWork.Query<AdjustmentReason>();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                query = query.Where(r => (r.Name != null && r.Name.ToLower().Contains(s)) || (r.Description != null && r.Description.ToLower().Contains(s)));
            }
            var items = query.OrderBy(r => r.Name).Select(r => new AdjustmentReasonDto
            {
                Id = r.Id,
                Name = r.Name ?? string.Empty,
                Description = r.Description,
                IsActive = r.IsActive,
                IsInbound = r.IsInbound
            }).ToList();
            return Ok(new ListResultDto<AdjustmentReasonDto> { Items = items, Total = items.Count });
        }

        // Two with the same name can't be told apart in a list. Names already doubled stay editable.
        private string? NameTaken(string name, int exceptId = 0)
        {
            var lower = name.Trim().ToLower();
            var other = _unitOfWork.Query<AdjustmentReason>().Where(x => x.Id != exceptId && x.Name != null && x.Name.ToLower() == lower)
                .Select(x => new { x.Name, x.IsActive }).FirstOrDefault();
            if (other == null) return null;
            return other.IsActive ? $"There's already a reason named \"{other.Name}\"."
                : $"There's already a reason named \"{other.Name}\", switched off. Turn it on again instead.";
        }

        [HttpPost]
        public async Task<ActionResult<AdjustmentReasonDto>> Create(CreateAdjustmentReasonRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "Name is required." });
            if (NameTaken(request.Name) is { } taken) return BadRequest(new { error = taken });
            var reason = new AdjustmentReason { Name = request.Name.Trim(), Description = request.Description, IsInbound = request.IsInbound, IsActive = true };
            await _unitOfWork.Repository<AdjustmentReason>().AddAsync(reason, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new AdjustmentReasonDto { Id = reason.Id, Name = reason.Name, Description = reason.Description, IsActive = reason.IsActive, IsInbound = reason.IsInbound });
        }

        // IsActive=false is the delete (soft) — see ProductCategoriesApiController.Update.
        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, UpdateAdjustmentReasonRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "Name is required." });
            var reason = await _unitOfWork.Repository<AdjustmentReason>().GetByIdAsync(id, ct);
            if (reason == null) return NotFound();
            if (!string.Equals(reason.Name, request.Name.Trim(), StringComparison.OrdinalIgnoreCase) && NameTaken(request.Name, id) is { } taken) return BadRequest(new { error = taken });
            // Past adjustments, and changes waiting for approval, take their direction from the reason: turning it round would show
            // stock that was added as removed.
            if (reason.IsInbound != request.IsInbound
                && (_unitOfWork.Query<Adjustment>().Any(a => a.ReasonId == id) || _unitOfWork.Query<StockChange>().Any(c => c.ReasonId == id)))
            {
                return BadRequest(new { error = $"\"{reason.Name}\" has already been used, so it can't switch between adding and removing stock. Add a new reason instead." });
            }

            reason.Name = request.Name.Trim();
            reason.Description = request.Description ?? string.Empty;
            reason.IsInbound = request.IsInbound;
            reason.IsActive = request.IsActive;
            await _unitOfWork.Repository<AdjustmentReason>().UpdateAsync(reason, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }
    }
}
