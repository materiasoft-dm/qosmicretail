using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Suppliers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // Suppliers page. Inactive suppliers are included, flagged, and sorted last — "delete" is a
    // soft delete (IsActive=false, see PUT below), and a hidden row couldn't be reactivated.
    [ApiController]
    [Route("api/suppliers")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_SUPPLIERS)]
    public class SuppliersApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;

        public SuppliersApiController(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        [HttpGet]
        public ActionResult<SupplierListResultDto> Get(string? search = null, int page = 1, int pageSize = 25, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 25;
            if (pageSize > 200) pageSize = 200;

            var query = _unitOfWork.Query<Supplier>();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                query = query.Where(sp => sp.Name != null && sp.Name.ToLower().Contains(s));
            }

            var total = query.Count();
            var items = query.OrderByDescending(sp => sp.IsActive).ThenBy(sp => sp.Name)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(sp => new SupplierListItemDto { Id = sp.Id, Name = sp.Name ?? string.Empty, IsActive = sp.IsActive })
                .ToList();
            var products = _unitOfWork.Query<Product>().Where(p => p.IsActive).Select(p => p.SupplierId ?? p.ProductCategory.SupplierId)
                .Where(id => id != null).GroupBy(id => id).Select(g => new { g.Key, Count = g.Count() }).ToDictionary(g => g.Key!.Value, g => g.Count);
            foreach (var item in items) item.ProductCount = products.GetValueOrDefault(item.Id);

            return Ok(new SupplierListResultDto { Items = items, Total = total });
        }

        // Two with the same name can't be told apart in a list. Names already doubled stay editable.
        private string? NameTaken(string name, int exceptId = 0)
        {
            var lower = name.Trim().ToLower();
            var other = _unitOfWork.Query<Supplier>().Where(x => x.Id != exceptId && x.Name != null && x.Name.ToLower() == lower)
                .Select(x => new { x.Name, x.IsActive }).FirstOrDefault();
            if (other == null) return null;
            return other.IsActive ? $"There's already a supplier named \"{other.Name}\"."
                : $"There's already a supplier named \"{other.Name}\", switched off. Turn it on again instead.";
        }

        [HttpPost]
        public async Task<ActionResult<SupplierListItemDto>> Create(CreateSupplierRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return BadRequest(new { error = "Name is required." });
            }

            if (NameTaken(request.Name) is { } taken) return BadRequest(new { error = taken });
            var supplier = new Supplier { Name = request.Name.Trim(), IsActive = true };
            await _unitOfWork.Repository<Supplier>().AddAsync(supplier, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            return Ok(new SupplierListItemDto { Id = supplier.Id, Name = supplier.Name, IsActive = supplier.IsActive });
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, UpdateSupplierRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "Name is required." });
            var supplier = await _unitOfWork.Repository<Supplier>().GetByIdAsync(id, ct);
            if (supplier == null) return NotFound();
            if (!string.Equals(supplier.Name, request.Name.Trim(), StringComparison.OrdinalIgnoreCase) && NameTaken(request.Name, id) is { } taken) return BadRequest(new { error = taken });

            supplier.Name = request.Name.Trim();
            supplier.IsActive = request.IsActive;
            await _unitOfWork.Repository<Supplier>().UpdateAsync(supplier, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }
    }
}
