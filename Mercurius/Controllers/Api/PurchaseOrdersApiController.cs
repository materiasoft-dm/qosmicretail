using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Services.Loyverse;
using Mercurius.Shared.Common;
using Mercurius.Shared.Products;
using Mercurius.Shared.PurchaseOrders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // JSON equivalent of PurchaseOrdersController — mirrors its status state machine exactly:
    // (Draft ->) PendingApproval -> Approved -> OrderSent -> ReceivedComplete|ReceivedIncomplete. Each
    // transition endpoint re-validates the current status server-side (never trusts the client),
    // same as the MVC actions.
    [ApiController]
    [Route("api/purchase-orders")]
    [Authorize]
    public class PurchaseOrdersApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        public PurchaseOrdersApiController(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        [HttpGet]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_LIST)]
        public ActionResult<ListResultDto<PurchaseOrderListItemDto>> Get(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var orders = _unitOfWork.Query<PurchaseOrder>().Where(o => o.IsActive).OrderByDescending(o => o.OrderDate).ToList();
            var supplierIds = orders.Select(o => o.SupplierId).Distinct().ToList();
            var supplierLookup = _unitOfWork.Query<Supplier>().Where(s => supplierIds.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Name ?? string.Empty);

            var items = orders.Select(o => new PurchaseOrderListItemDto
            {
                Id = o.Id,
                OrderNumber = o.OrderNumber,
                SupplierName = supplierLookup.TryGetValue(o.SupplierId, out var n) ? n : string.Empty,
                Status = o.Status,
                OrderDate = o.OrderDate,
                CanEdit = CanEdit(o)
            }).ToList();
            return Ok(new ListResultDto<PurchaseOrderListItemDto> { Items = items, Total = items.Count });
        }

        [HttpGet("{id}")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_LIST)]
        public async Task<ActionResult<PurchaseOrderDetailDto>> GetDetail(int id, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null || !order.IsActive) return NotFound();

            var supplier = await _unitOfWork.Repository<Supplier>().GetByIdAsync(order.SupplierId, ct);
            var items = (await _unitOfWork.Repository<PurchaseOrderItem>().FindAsync(poi => poi.PurchaseOrderId == order.Id, ct))
                .OrderBy(i => i.Id).ToList();
            var productIds = items.Select(i => i.ProductId).Distinct().ToList();
            var productsById = productIds.Count == 0
                ? new Dictionary<int, Product>()
                : (await _unitOfWork.Repository<Product>().FindAsync(p => productIds.Contains(p.Id), ct)).ToDictionary(p => p.Id);
            var seesCost = User.SeesCost();

            return Ok(new PurchaseOrderDetailDto
            {
                Id = order.Id,
                OrderNumber = order.OrderNumber,
                SupplierId = order.SupplierId,
                SupplierName = supplier?.Name ?? string.Empty,
                Status = order.Status,
                CanEdit = CanEdit(order),
                OrderDate = order.OrderDate,
                ApprovedDate = order.ApprovedDate,
                SentDate = order.SentDate,
                Notes = order.Notes,
                FromAddedStock = new AddedStock(_unitOfWork).IsRecorded(order.Id),
                Shipments = !Has(Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_VIEW) ? new()
                    : _unitOfWork.Query<ShipmentArrival>().Where(s => s.PurchaseOrderId == order.Id && s.IsActive).OrderBy(s => s.ShipmentArrivalDate).ThenBy(s => s.Id)
                        .Select(s => new PurchaseOrderShipmentDto { Id = s.Id, Date = s.ShipmentArrivalDate, StatusName = s.ShipmentArrivalStatus.Name }).ToList(),
                Items = items.Select(i => new PurchaseOrderLineDto
                {
                    ProductId = i.ProductId,
                    ProductName = productsById.TryGetValue(i.ProductId, out var p) ? p.Name ?? string.Empty : "(deleted product)",
                    ProductCode = productsById.TryGetValue(i.ProductId, out var pc) ? pc.ProductCode ?? string.Empty : string.Empty,
                    Quantity = i.Quantity,
                    EstimatedUnitCost = seesCost ? i.EstimatedUnitCost : null,
                    ReceivedQuantity = i.ReceivedQuantity
                }).ToList()
            });
        }

        // The classic Edit page never saved anything (it posted to an action that doesn't exist),
        // so this is the first working PO edit. Only a Draft or PendingApproval order can change — after
        // approval the approved contents are what the supplier gets. Who may: see CanEdit.
        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int id, UpdatePurchaseOrderRequest request, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null || !order.IsActive) return NotFound();
            if (!MayEdit(order)) return Forbid();
            if (order.Status is not (Draft or "PendingApproval"))
            {
                return BadRequest(new { error = "Only drafts and orders that are still pending approval can be edited." });
            }
            if (request.Draft && order.Status != Draft)
            {
                return BadRequest(new { error = "This order was already sent for approval, so it can't go back to a draft." });
            }
            if (CheckLines(request.Draft, request.SupplierId, request.Lines) is string problem) return BadRequest(new { error = problem });
            if (!_unitOfWork.Query<Supplier>().Any(s => s.Id == request.SupplierId))
            {
                return BadRequest(new { error = "That supplier doesn't exist." });
            }

            if (order.Status == Draft && !request.Draft)
            {
                order.Status = "PendingApproval";
                order.OrderDate = DateTime.UtcNow; // ordered now, not when the draft was started
            }
            order.SupplierId = request.SupplierId;
            order.Notes = request.Notes;
            order.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Repository<PurchaseOrder>().UpdateAsync(order, ct);

            var itemRepo = _unitOfWork.Repository<PurchaseOrderItem>();
            var before = (await itemRepo.FindAsync(poi => poi.PurchaseOrderId == order.Id, ct)).OrderBy(i => i.Id).ToList();
            // Someone who may not see costs wasn't sent them, so their save can't clear them: each item keeps the cost it had.
            var keptCosts = User.SeesCost() ? new()
                : before.GroupBy(i => i.ProductId).ToDictionary(g => g.Key, g => new Queue<decimal?>(g.Select(i => i.EstimatedUnitCost)));
            var hiddenCosts = HiddenCosts(request.Lines.Select(l => l.ProductId));
            foreach (var existing in before)
            {
                await itemRepo.DeleteAsync(existing.Id, ct);
            }
            foreach (var line in request.Lines)
            {
                var hidden = keptCosts.TryGetValue(line.ProductId, out var costs) && costs.TryDequeue(out var kept) ? kept : hiddenCosts.GetValueOrDefault(line.ProductId);
                await itemRepo.AddAsync(new PurchaseOrderItem
                {
                    PurchaseOrderId = order.Id,
                    ProductId = line.ProductId,
                    Quantity = line.Quantity,
                    EstimatedUnitCost = line.EstimatedUnitCost ?? hidden
                }, ct);
            }
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok();
        }

        // Lookups for the PO form: gated on the list permission (not Create) so a user who may
        // only edit orders can still load them. They only expose names/codes already visible on POs.
        [HttpGet("suppliers")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_LIST)]
        public ActionResult<List<SupplierOptionDto>> GetSuppliers()
        {
            var items = _unitOfWork.Query<Supplier>().Where(s => s.IsActive).OrderBy(s => s.Name)
                .Select(s => new SupplierOptionDto { Id = s.Id, Name = s.Name ?? string.Empty }).ToList();
            return Ok(items);
        }

        // code: a scanned barcode or SKU, matched exactly.
        [HttpGet("products")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_LIST)]
        public ActionResult<List<ProductOptionDto>> GetProducts(string? search = null, string? code = null)
        {
            var query = _unitOfWork.Query<Product>().Where(p => p.IsActive);
            if (!string.IsNullOrWhiteSpace(code))
            {
                query = query.WithCode(code);
            }
            else if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                query = query.Where(p => (p.Name != null && p.Name.ToLower().Contains(s)) || (p.ProductCode != null && p.ProductCode.ToLower().Contains(s))
                    || (p.Barcode != null && p.Barcode.ToLower().Contains(s)));
            }
            var items = query.OrderBy(p => p.Name).Take(50)
                .Select(p => new ProductOptionDto
                {
                    Id = p.Id, Name = p.Name ?? string.Empty, ProductCode = p.ProductCode ?? string.Empty, SupplierId = p.SupplierId ?? p.ProductCategory.SupplierId
                }).ToList();
            return Ok(items);
        }

        // What sold out in the last months or is running out, most urgent first: "Add low stock items" on the order form (LowStock has the rule and the quantities).
        [HttpGet("low-stock")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE)]
        public async Task<ActionResult<List<LowStockItemDto>>> GetLowStock([Range(1, LowStock.MaxSoldOutMonths)] int soldOutMonths = LowStock.DefaultSoldOutMonths, CancellationToken ct = default) =>
            Ok(await LowStockItems.GetAsync(_unitOfWork, User.SeesCost(), soldOutMonths, ct));

        [HttpPost]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE)]
        public async Task<IActionResult> Create(CreatePurchaseOrderRequest request, CancellationToken ct = default)
        {
            if (CheckLines(request.Draft, request.SupplierId, request.Lines) is string problem) return BadRequest(new { error = problem });
            // Tenant-filtered lookups: another business's supplier or product isn't found.
            if (!_unitOfWork.Query<Supplier>().Any(s => s.Id == request.SupplierId))
            {
                return BadRequest(new { error = "That supplier wasn't found." });
            }
            var lineProductIds = request.Lines.Select(l => l.ProductId).Distinct().ToList();
            if (_unitOfWork.Query<Product>().Count(p => lineProductIds.Contains(p.Id)) != lineProductIds.Count)
            {
                return BadRequest(new { error = "A product on this order wasn't found." });
            }

            var order = new PurchaseOrder
            {
                SupplierId = request.SupplierId,
                OrderNumber = $"PO-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString()[..4].ToUpper()}",
                OrderDate = DateTime.UtcNow,
                Notes = request.Notes,
                Status = request.Draft ? Draft : "PendingApproval",
                CreatedDate = DateTime.UtcNow,
                CreatedBy = CurrentUserId
            };
            await _unitOfWork.Repository<PurchaseOrder>().AddAsync(order, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            var hiddenCosts = HiddenCosts(lineProductIds);
            foreach (var line in request.Lines)
            {
                await _unitOfWork.Repository<PurchaseOrderItem>().AddAsync(new PurchaseOrderItem
                {
                    PurchaseOrderId = order.Id,
                    ProductId = line.ProductId,
                    Quantity = line.Quantity,
                    EstimatedUnitCost = line.EstimatedUnitCost ?? hiddenCosts.GetValueOrDefault(line.ProductId)
                }, ct);
            }
            await _unitOfWork.SaveChangesAsync(ct);

            return Ok(new { id = order.Id, orderNumber = order.OrderNumber });
        }

        // ------------------------------------------------------------------ drafts

        // The drafts the caller may add to, newest first.
        [HttpGet("drafts")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE)]
        public ActionResult<List<PurchaseOrderDraftDto>> GetDrafts()
        {
            var drafts = _unitOfWork.Query<PurchaseOrder>().Where(o => o.IsActive && o.Status == Draft)
                .OrderByDescending(o => o.OrderDate).ToList().Where(MayEdit).ToList();
            var ids = drafts.Select(o => o.Id).ToList();
            var supplierIds = drafts.Select(o => o.SupplierId).Distinct().ToList();
            var suppliers = _unitOfWork.Query<Supplier>().Where(s => supplierIds.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Name ?? string.Empty);
            var counts = _unitOfWork.Query<PurchaseOrderItem>().Where(i => ids.Contains(i.PurchaseOrderId))
                .GroupBy(i => i.PurchaseOrderId).Select(g => new { g.Key, Count = g.Count() }).ToDictionary(g => g.Key, g => g.Count);
            return Ok(drafts.Select(o => new PurchaseOrderDraftDto
            {
                Id = o.Id,
                OrderNumber = o.OrderNumber,
                SupplierId = o.SupplierId,
                SupplierName = suppliers.GetValueOrDefault(o.SupplierId, string.Empty),
                ItemCount = counts.GetValueOrDefault(o.Id)
            }).ToList());
        }

        // A new item by name only, for roles that order but can't add products: it gets a temporary SKU and no prices.
        [HttpPost("new-item")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_ADD_ITEM)]
        public async Task<IActionResult> CreateNewItem(NewItemRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "The item's name is required." });
            if (NewItems.AlreadyHere(_unitOfWork, request.Name) is string problem) return Conflict(new { error = problem });

            var product = new Product
            {
                ProductCode = TemporarySku.New(),
                Name = request.Name.Trim(),
                Description = string.Empty,
                Note = string.Empty,
                CustomWarning = string.Empty,
                Model = string.Empty,
                ImageFilename = string.Empty,
                IsActive = true,
                CreateDate = DateTime.UtcNow,
                CreatedBy = CurrentUserId
            };
            await _unitOfWork.Repository<Product>().AddAsync(product, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new CreatedProductDto { Id = product.Id, ProductCode = product.ProductCode });
        }

        // Adds one item to a draft (the dashboard's quick add). An item already on it gets the quantity added.
        [HttpPost("{id}/items")]
        public async Task<IActionResult> AddDraftItem(int id, CreatePurchaseOrderLineRequest line, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null || !order.IsActive) return NotFound(new { error = "That draft no longer exists." });
            if (!MayEdit(order)) return Forbid();
            if (order.Status != Draft) return BadRequest(new { error = "That order is no longer a draft." });
            if (line.Quantity <= 0) return BadRequest(new { error = "Enter a quantity." });
            if (!_unitOfWork.Query<Product>().Any(p => p.Id == line.ProductId)) return BadRequest(new { error = "That item wasn't found." });

            var repo = _unitOfWork.Repository<PurchaseOrderItem>();
            var existing = (await repo.FindAsync(i => i.PurchaseOrderId == id && i.ProductId == line.ProductId, ct)).FirstOrDefault();
            if (existing != null)
            {
                existing.Quantity += line.Quantity;
                existing.EstimatedUnitCost = line.EstimatedUnitCost ?? existing.EstimatedUnitCost;
                await repo.UpdateAsync(existing, ct);
            }
            else
            {
                await repo.AddAsync(new PurchaseOrderItem
                {
                    PurchaseOrderId = id, ProductId = line.ProductId, Quantity = line.Quantity,
                    EstimatedUnitCost = line.EstimatedUnitCost ?? HiddenCosts([line.ProductId]).GetValueOrDefault(line.ProductId)
                }, ct);
            }
            order.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Repository<PurchaseOrder>().UpdateAsync(order, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok();
        }

        // Throws a draft away (soft delete). Anything past a draft is a record and stays.
        [HttpDelete("{id}")]
        public async Task<IActionResult> DiscardDraft(int id, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null || !order.IsActive) return NotFound();
            if (!MayEdit(order)) return Forbid();
            if (order.Status != Draft) return BadRequest(new { error = "Only drafts can be discarded." });

            order.IsActive = false;
            order.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Repository<PurchaseOrder>().UpdateAsync(order, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok();
        }

        [HttpPost("{id}/approve")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_APPROVE)]
        public async Task<IActionResult> Approve(int id, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null) return NotFound();
            if (order.Status != "PendingApproval") return BadRequest(new { error = "Order is not pending approval." });

            order.Status = "Approved";
            order.ApprovedDate = DateTime.UtcNow;
            order.ApprovedBy = CurrentUserId;
            order.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Repository<PurchaseOrder>().UpdateAsync(order, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new { status = order.Status });
        }

        [HttpPost("{id}/mark-sent")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_EDIT)]
        public async Task<IActionResult> MarkSent(int id, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null) return NotFound();
            if (order.Status != "Approved") return BadRequest(new { error = "Order is not approved." });

            order.Status = "OrderSent";
            order.SentDate = DateTime.UtcNow;
            order.SentBy = CurrentUserId;
            order.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Repository<PurchaseOrder>().UpdateAsync(order, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new { status = order.Status });
        }

        // Only changes the order's label — no stock moves. The screens no longer offer it: an order is
        // received by recording its shipment as Received (ShipmentsApiController), which adds the stock
        // and sets the order's status itself. Kept for scripts that call it.
        [HttpPost("{id}/mark-received")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_EDIT)]
        public async Task<IActionResult> MarkReceived(int id, [FromQuery] bool isComplete, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null) return NotFound();
            if (order.Status != "OrderSent") return BadRequest(new { error = "Order has not been sent." });

            order.Status = isComplete ? "ReceivedComplete" : "ReceivedIncomplete";
            order.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Repository<PurchaseOrder>().UpdateAsync(order, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok(new { status = order.Status });
        }

        private const string Draft = "Draft";

        // The edit permission, or your own draft: a role that can only create orders must be able to finish one.
        private bool MayEdit(PurchaseOrder order) =>
            Has(Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_EDIT)
            || (order.Status == Draft && order.CreatedBy == CurrentUserId && Has(Mercurius.Common.ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE));

        private bool CanEdit(PurchaseOrder order) => order.Status is Draft or "PendingApproval" && MayEdit(order);

        private bool Has(string permission) => User.HasClaim(Mercurius.Common.Constants.MercuriusClaimTypes.AccessPages, permission);

        // Null when fine. A draft only needs its supplier; the items and quantities can come later.
        private static string? CheckLines(bool draft, int supplierId, List<CreatePurchaseOrderLineRequest> lines)
        {
            if (supplierId <= 0) return "Choose a supplier.";
            if (lines.Any(l => l.ProductId <= 0 || l.Quantity < 0)) return "An item on this order isn't valid.";
            if (!draft && (lines.Count == 0 || lines.Any(l => l.Quantity == 0))) return "Add at least one item, and a quantity for each.";
            return null;
        }

        // Someone who may not see costs is never shown one to fill in, so their items get what the form offers everyone else:
        // what the item costs now. Whoever approves the order then still sees what it comes to.
        private Dictionary<int, decimal?> HiddenCosts(IEnumerable<int> productIds)
        {
            if (User.SeesCost()) return new();
            var ids = productIds.Distinct().ToList();
            return _unitOfWork.Query<Product>().Where(p => ids.Contains(p.Id)).ToDictionary(p => p.Id, p => p.CurrentCostPrice);
        }

        private Guid CurrentUserId =>
            Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : Guid.Empty;
    }
}
