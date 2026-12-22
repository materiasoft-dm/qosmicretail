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
    // Settings → Discounts: the discounts a business offers. Setup only; the till doesn't apply
    // them yet. There is no delete: a discount is switched off instead.
    [ApiController]
    [Route("api/discounts")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_DISCOUNTS)]
    public class DiscountsApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        public DiscountsApiController(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        [HttpGet]
        public ActionResult<ListResultDto<DiscountDto>> Get(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var items = _unitOfWork.Query<Discount>()
                .OrderByDescending(d => d.IsActive).ThenBy(d => d.Name)
                .ToList().Select(ToDto).ToList();
            return Ok(new ListResultDto<DiscountDto> { Items = items, Total = items.Count });
        }

        [HttpPost]
        public async Task<ActionResult<DiscountDto>> Create(SaveDiscountRequest request, CancellationToken ct = default)
        {
            if (Check(request, 0) is string error) return BadRequest(new { error });
            var discount = new Discount
            {
                Name = request.Name.Trim(),
                IsPercentage = request.IsPercentage,
                Value = request.Value,
                IsActive = request.IsActive
            };
            await _unitOfWork.Repository<Discount>().AddAsync(discount, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(ToDto(discount));
        }

        [HttpPut("{id}")]
        public async Task<ActionResult<DiscountDto>> Update(int id, SaveDiscountRequest request, CancellationToken ct = default)
        {
            // Tenant-filtered, so another business's id is simply not found.
            var discount = (await _unitOfWork.Repository<Discount>().FindAsync(d => d.Id == id, ct)).FirstOrDefault();
            if (discount == null) return NotFound(new { error = "This discount no longer exists." });
            if (discount.Version != request.Version)
            {
                return Conflict(new { error = "Someone else changed this discount. Close this, check the new values and try again." });
            }
            if (Check(request, id) is string error) return BadRequest(new { error });

            discount.Name = request.Name.Trim();
            discount.IsPercentage = request.IsPercentage;
            discount.Value = request.Value;
            discount.IsActive = request.IsActive;
            await _unitOfWork.Repository<Discount>().UpdateAsync(discount, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(ToDto(discount));
        }

        private string? Check(SaveDiscountRequest request, int id)
        {
            if (DiscountRules.Check(request.Name, request.IsPercentage, request.Value) is string error) return error;
            // Two with the same name couldn't be told apart when picking one.
            var name = request.Name.Trim().ToLowerInvariant();
            return _unitOfWork.Query<Discount>().Any(d => d.Id != id && d.Name.ToLower() == name)
                ? "There is already a discount with this name."
                : null;
        }

        private static DiscountDto ToDto(Discount d) => new()
        {
            Id = d.Id, Name = d.Name, IsPercentage = d.IsPercentage, Value = d.Value, IsActive = d.IsActive, Version = d.Version
        };
    }
}
