using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Shipments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Settings → Receipt names: the receipt wordings the receipt reader has learned per supplier
    /// (<see cref="ReceiptNameMemory"/>), to check, correct, add or remove. Online only, under /api/admin so the
    /// offline worker never saves it.
    /// </summary>
    [ApiController]
    [Route("api/admin/receipt-names")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_RECEIPT_NAMES)]
    public class ReceiptNamesApiController : ControllerBase
    {
        private const int MaxRows = 1000;
        private readonly IUnitOfWork _unitOfWork;

        public ReceiptNamesApiController(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        /// <param name="supplierId">A supplier's id, 0 for every supplier, -1 for wordings saved with no supplier.</param>
        [HttpGet]
        public ActionResult<List<ReceiptNameDto>> Get([FromQuery] string? search, [FromQuery] int supplierId = 0)
        {
            var query = _unitOfWork.Query<ReceiptName>().Where(r => r.IsActive);
            if (supplierId > 0) query = query.Where(r => r.SupplierId == supplierId);
            else if (supplierId < 0) query = query.Where(r => r.SupplierId == null);

            var term = (search ?? "").Trim();
            if (term.Length > 0)
            {
                var lower = term.ToLowerInvariant();
                var normalized = ReceiptWording.Normalize(term);
                query = query.Where(r => r.ReceiptText.ToLower().Contains(lower)
                    || (normalized.Length > 0 && r.NormalizedText.Contains(normalized))
                    || (r.Product.Name != null && r.Product.Name.ToLower().Contains(lower))
                    || (r.Product.ProductCode != null && r.Product.ProductCode.ToLower().Contains(lower)));
            }

            var rows = query
                .OrderByDescending(r => r.LastConfirmedUtc)
                .Take(MaxRows)
                .Select(r => new ReceiptNameDto
                {
                    Id = r.Id,
                    ReceiptText = r.ReceiptText,
                    SupplierId = r.SupplierId,
                    SupplierName = r.Supplier != null ? r.Supplier.Name : "",
                    ProductId = r.ProductId,
                    ProductName = r.Product.Name ?? "",
                    ProductCode = r.Product.ProductCode ?? "",
                    TimesConfirmed = r.TimesConfirmed,
                    LastConfirmedUtc = r.LastConfirmedUtc,
                })
                .ToList();
            return Ok(rows);
        }

        // Pickers for the edit dialog (so this page doesn't need the Shipments permissions).
        [HttpGet("suppliers")]
        public ActionResult<List<Mercurius.Shared.Common.SupplierOptionDto>> Suppliers() =>
            Ok(_unitOfWork.Query<Supplier>().Where(s => s.IsActive).OrderBy(s => s.Name)
                .Select(s => new Mercurius.Shared.Common.SupplierOptionDto { Id = s.Id, Name = s.Name ?? "" }).ToList());

        [HttpGet("products")]
        public ActionResult<List<ReceivableProductDto>> Products([FromQuery] string? search)
        {
            var query = _unitOfWork.Query<Product>().Where(p => p.IsActive);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                query = query.Where(p => (p.Name != null && p.Name.ToLower().Contains(s)) || (p.ProductCode != null && p.ProductCode.ToLower().Contains(s))
                    || (p.Barcode != null && p.Barcode.ToLower().Contains(s)));
            }
            return Ok(query.OrderBy(p => p.Name).Take(30).Select(p => new ReceivableProductDto
            {
                Id = p.Id, Name = p.Name ?? "", ProductCode = p.ProductCode ?? "",
            }).ToList());
        }

        [HttpPost]
        public async Task<ActionResult<ReceiptNameDto>> Create([FromBody] SaveReceiptNameRequest request, CancellationToken ct)
        {
            var (text, normalized, error) = Validate(request);
            if (error != null) return BadRequest(new { error });
            var supplierId = request.SupplierId is > 0 ? request.SupplierId : null;

            // Teaching a wording that is already saved (or was removed) just points it at this product.
            var row = _unitOfWork.Query<ReceiptName>()
                .Where(r => r.SupplierId == supplierId && r.NormalizedText == normalized)
                .OrderByDescending(r => r.IsActive).FirstOrDefault();
            var now = DateTime.UtcNow;
            if (row == null)
            {
                row = new ReceiptName
                {
                    SupplierId = supplierId, ReceiptText = text, NormalizedText = normalized, ProductId = request.ProductId,
                    TimesConfirmed = 0, CreatedUtc = now, LastConfirmedUtc = now, IsActive = true,
                };
                await _unitOfWork.Repository<ReceiptName>().AddAsync(row, ct);
            }
            else
            {
                row.ReceiptText = text;
                row.ProductId = request.ProductId;
                row.LastConfirmedUtc = now;
                row.IsActive = true;
                await _unitOfWork.Repository<ReceiptName>().UpdateAsync(row, ct);
            }
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new { id = row.Id });
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, [FromBody] SaveReceiptNameRequest request, CancellationToken ct)
        {
            var row = await _unitOfWork.Repository<ReceiptName>().GetByIdAsync(id, ct);
            if (row == null || !row.IsActive) return NotFound(new { error = "That receipt name wasn't found. It may have been removed." });

            var (text, normalized, error) = Validate(request);
            if (error != null) return BadRequest(new { error });
            var supplierId = request.SupplierId is > 0 ? request.SupplierId : null;

            if (_unitOfWork.Query<ReceiptName>().Any(r => r.Id != id && r.IsActive && r.SupplierId == supplierId && r.NormalizedText == normalized))
                return Conflict(new { error = "That wording is already saved for this supplier. Edit or remove that one instead." });

            if (row.ProductId != request.ProductId) row.TimesConfirmed = 0;
            row.ReceiptText = text;
            row.NormalizedText = normalized;
            row.SupplierId = supplierId;
            row.ProductId = request.ProductId;
            await _unitOfWork.Repository<ReceiptName>().UpdateAsync(row, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        // Soft delete: the reader stops using it, and a later shipment can teach it again.
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id, CancellationToken ct)
        {
            var row = await _unitOfWork.Repository<ReceiptName>().GetByIdAsync(id, ct);
            if (row == null) return NotFound();
            if (row.IsActive)
            {
                row.IsActive = false;
                await _unitOfWork.Repository<ReceiptName>().UpdateAsync(row, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }
            return NoContent();
        }

        private (string Text, string Normalized, string? Error) Validate(SaveReceiptNameRequest request)
        {
            var text = ReceiptWording.Clean(request.ReceiptText);
            var normalized = ReceiptNameMemory.Shorten(ReceiptWording.Normalize(text));
            if (normalized.Length == 0) return (text, normalized, "Type the wording as it's printed on the receipt.");
            if (!_unitOfWork.Query<Product>().Any(p => p.Id == request.ProductId && p.IsActive))
                return (text, normalized, "Choose the product this wording means.");
            if (request.SupplierId is int supplierId && supplierId > 0 && !_unitOfWork.Query<Supplier>().Any(s => s.Id == supplierId))
                return (text, normalized, "That supplier wasn't found.");
            return (text, normalized, null);
        }
    }
}
