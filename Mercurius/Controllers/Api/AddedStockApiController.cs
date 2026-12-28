using System.Security.Claims;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Auditing;
using Mercurius.Services.Loyverse;
using Mercurius.Shared.Common;
using Mercurius.Shared.Shipments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Shipments → Stock added in Loyverse: which of it was a delivery (AddedStock). It makes an order that is received without having been
    /// approved, so it takes the permission to approve orders as well as the one to receive shipments. Online only.
    /// </summary>
    [ApiController]
    [Route("api/added-stock")]
    [Authorize(Policy = P.SHIPMENT_CREATE)]
    public class AddedStockApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly AddedStock _addedStock;
        private readonly IAuditLogger _audit;

        public AddedStockApiController(IUnitOfWork unitOfWork, AddedStock addedStock, IAuditLogger audit)
        {
            _unitOfWork = unitOfWork;
            _addedStock = addedStock;
            _audit = audit;
        }

        private Guid UserId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
        private bool Can(string permission) => User.HasClaim(MercuriusClaimTypes.AccessPages, permission);
        private static int Offset(int? minutes) => Math.Clamp(minutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes, -14 * 60, 14 * 60);

        // For the Shipments page.
        [HttpGet("summary")]
        public ActionResult<AddedStockSummaryDto> GetSummary() => Ok(new AddedStockSummaryDto
        {
            Connected = LoyverseSyncService.IsConnected(_unitOfWork),
            ToCheck = Can(P.PURCHASE_ORDERS_APPROVE) ? _addedStock.CountToCheck() : 0
        });

        [HttpGet]
        [Authorize(Policy = P.PURCHASE_ORDERS_APPROVE)]
        public ActionResult<ListResultDto<AddedStockDto>> Get(bool notDeliveries = false, int? utcOffsetMinutes = null)
        {
            var items = _addedStock.Get(notDeliveries, User.SeesCost() || Can(P.SHIPMENT_VIEW_COSTPRICE), Offset(utcOffsetMinutes));
            return Ok(new ListResultDto<AddedStockDto> { Items = items, Total = items.Count });
        }

        [HttpPost("delivery")]
        [Authorize(Policy = P.PURCHASE_ORDERS_APPROVE)]
        public async Task<ActionResult<RecordedDeliveryDto>> Record(RecordDeliveryRequest request, CancellationToken ct = default)
        {
            var result = await _addedStock.RecordAsync(request, UserId, Offset(request.UtcOffsetMinutes), ct);
            if (result.Order is not { } order) return Refused(result);
            await _audit.LogAsync(AuditActions.AddedStockRecorded, $"Recorded stock added in Loyverse as {(request.PurchaseOrderId == null ? "" : "a delivery of ")}{order.OrderNumber}",
                new { request.DeliveredOn, request.ReceiptNumber, Adjustments = request.Items.Select(i => i.AddedStockId) }, entityType: "PurchaseOrder", entityId: order.Id.ToString());
            return Ok(new RecordedDeliveryDto { Id = order.Id, OrderNumber = order.OrderNumber });
        }

        [HttpPost("delivery/{purchaseOrderId:int}/undo")]
        [Authorize(Policy = P.PURCHASE_ORDERS_APPROVE)]
        public async Task<IActionResult> Undo(int purchaseOrderId, CancellationToken ct = default)
        {
            var result = await _addedStock.UndoAsync(purchaseOrderId, UserId, ct);
            if (result.Order is not { } order) return Refused(result);
            await _audit.LogAsync(AuditActions.AddedStockUndone, $"Took back what was recorded for {order.OrderNumber} from stock added in Loyverse",
                entityType: "PurchaseOrder", entityId: order.Id.ToString());
            return Ok();
        }

        [HttpPost("set-aside")]
        [Authorize(Policy = P.PURCHASE_ORDERS_APPROVE)]
        public async Task<IActionResult> SetAside(SetAsideAddedStockRequest request, CancellationToken ct = default)
        {
            var changed = await _addedStock.SetAsideAsync(request.Ids, request.NotADelivery, ct);
            if (changed > 0)
                await _audit.LogAsync(AuditActions.AddedStockSetAside, $"Marked {changed} stock addition(s) from Loyverse as {(request.NotADelivery ? "not a delivery" : "possibly a delivery")}",
                    new { Adjustments = request.Ids });
            return Ok();
        }

        private ObjectResult Refused(AddedStock.Result result) =>
            StatusCode(result.Conflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest, new { error = result.Error });
    }
}
