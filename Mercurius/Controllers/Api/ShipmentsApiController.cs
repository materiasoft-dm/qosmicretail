using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Common;
using Mercurius.Shared.Shipments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // Shipments received against purchase orders. PO options are limited to orders that can still be
    // received against; a new shipment defaults to the "Pending" status (Id 1, per Program.cs's seeded
    // ShipmentArrivalStatuses) and to today's date. A shipment recorded as Received (Id 2) is what puts
    // stock on the shelf — see StockReceiving.
    [ApiController]
    [Route("api/shipments")]
    [Authorize]
    public class ShipmentsApiController : ControllerBase
    {
        private const int PendingStatusId = 1;
        private const int ReceivedStatusId = 2;
        // Keep the base64 JSON request below Vision's 10 MB request-object limit.
        private const int MaxReceiptImageBytes = 7 * 1024 * 1024;
        private readonly IUnitOfWork _unitOfWork;
        private readonly Mercurius.Services.StockReceiving _stockReceiving;
        private readonly Mercurius.Services.GoogleVisionReceiptOcr _receiptOcr;
        private readonly Mercurius.Services.ClaudeReceiptReader _claudeReader;
        private readonly Mercurius.Services.ChatReceiptReader _chatReader;
        private readonly Mercurius.Services.ReceiptReaderSettings _readerSettings;
        private readonly IAuthorizationService _authorization;
        private readonly Mercurius.Services.ReceiptNameMemory _receiptNames;
        private readonly ILogger<ShipmentsApiController> _logger;

        public ShipmentsApiController(IUnitOfWork unitOfWork, Mercurius.Services.StockReceiving stockReceiving,
            Mercurius.Services.GoogleVisionReceiptOcr receiptOcr, Mercurius.Services.ClaudeReceiptReader claudeReader,
            Mercurius.Services.ChatReceiptReader chatReader, Mercurius.Services.ReceiptReaderSettings readerSettings,
            Mercurius.Services.ReceiptNameMemory receiptNames,
            IAuthorizationService authorization, ILogger<ShipmentsApiController> logger)
        {
            _receiptNames = receiptNames;
            _unitOfWork = unitOfWork;
            _stockReceiving = stockReceiving;
            _receiptOcr = receiptOcr;
            _claudeReader = claudeReader;
            _chatReader = chatReader;
            _readerSettings = readerSettings;
            _authorization = authorization;
            _logger = logger;
        }

        [HttpPost("receipt-scan")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_CREATE)]
        [RequestSizeLimit(MaxReceiptImageBytes + 64 * 1024)]
        public async Task<ActionResult<ReceiptScanResponseDto>> ScanReceipt([FromForm] IFormFile? receipt,
            [FromForm] int? purchaseOrderId, [FromForm] string? model = null, [FromForm] int? supplierId = null, CancellationToken ct = default)
        {
            if (receipt == null || receipt.Length == 0)
                return BadRequest(new { error = "Choose a receipt photo first." });
            if (receipt.Length > MaxReceiptImageBytes)
                return BadRequest(new { error = "The receipt image must be 7 MB or smaller." });

            byte[] image;
            await using (var stream = receipt.OpenReadStream())
            using (var buffer = new MemoryStream())
            {
                await stream.CopyToAsync(buffer, ct);
                image = buffer.ToArray();
            }
            if (!IsSupportedReceiptImage(image))
                return BadRequest(new { error = "Use a JPEG, PNG, or WebP receipt photo." });

            IQueryable<Product> productQuery = _unitOfWork.Query<Product>().Where(p => p.IsActive);
            if (purchaseOrderId is > 0)
            {
                var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(purchaseOrderId.Value, ct);
                if (order == null) return NotFound(new { error = "That purchase order wasn't found." });
                if (!Mercurius.Services.StockReceiving.ReceivablePurchaseOrderStatuses.Contains(order.Status))
                    return BadRequest(new { error = "That purchase order can't be received against." });

                var productIds = _unitOfWork.Query<PurchaseOrderItem>()
                    .Where(line => line.PurchaseOrderId == order.Id)
                    .Select(line => line.ProductId).Distinct().ToList();
                productQuery = productQuery.Where(product => productIds.Contains(product.Id));
            }

            var products = productQuery.ToList();

            // What this supplier's receipts have been taught to mean (Settings → Receipt names): matched first, and
            // shown to the AI as examples. A saved product outside a purchase order's lines still counts: it arrived.
            var names = _receiptNames.Load(supplierId);
            var savedLookup = Mercurius.Services.ReceiptNameMemory.Lookup(names, supplierId);
            var known = products.ToDictionary(p => p.Id);
            var missing = savedLookup.Values.Where(id => !known.ContainsKey(id)).Distinct().ToList();
            if (missing.Count > 0)
                foreach (var extra in _unitOfWork.Query<Product>().Where(p => p.IsActive && missing.Contains(p.Id)).ToList())
                    known[extra.Id] = extra;
            var catalogById = products.ToDictionary(p => p.Id);
            var examples = Mercurius.Services.ReceiptNameMemory.ExamplesText(names, catalogById, supplierId is > 0);

            // The business's chosen model reads and matches in one step (Settings → Receipt reader). Someone who
            // may change that setting can also try another model for one photo. Google Cloud Vision +
            // ReceiptLineMatcher is the fallback when the chosen model fails.
            var choice = await _readerSettings.ModelAsync(ct);
            if (!string.IsNullOrWhiteSpace(model) && model != choice && ReceiptReaderModels.IsValid(model)
                && (await _authorization.AuthorizeAsync(User, Mercurius.Common.ModuleRegistry.Pages.CONFIG_RECEIPT_READER)).Succeeded)
                choice = model;

            var business = await Mercurius.Services.TenantBusiness.OfAsync(_unitOfWork, User, ct);
            string? failure = null;
            if (choice != ReceiptReaderModels.GoogleVision)
            {
                var isClaude = choice.StartsWith(ReceiptReaderModels.ClaudePrefix);
                var isGemini = choice.StartsWith(ReceiptReaderModels.GeminiPrefix);
                var key = await _readerSettings.KeyAsync(isClaude ? Mercurius.Services.ReceiptReaderSettings.AnthropicRow
                    : isGemini ? Mercurius.Services.ReceiptReaderSettings.GeminiRow : Mercurius.Services.ReceiptReaderSettings.NvidiaRow, ct);
                var name = ReceiptReaderModels.DisplayName(choice);
                if (key == null)
                    failure = $"No {(isClaude ? "Claude (Anthropic)" : isGemini ? "Gemini" : "NVIDIA")} API key is set. Add one in Settings → Receipt reader.";
                else if (isClaude && image.Length > Mercurius.Services.ClaudeReceiptReader.MaxImageBytes)
                    failure = "The photo is over Claude's 5 MB limit.";
                else
                {
                    try
                    {
                        var id = ReceiptReaderModels.ModelId(choice);
                        var result = isClaude
                            ? await _claudeReader.ReadAsync(image, products, key, id, business, ct, examples)
                            : await _chatReader.ReadAsync(image, products, key, id, isGemini ? Mercurius.Services.ChatReceiptReader.Gemini : Mercurius.Services.ChatReceiptReader.Nvidia, business, ct, examples);
                        Mercurius.Services.ReceiptNameMemory.Apply(result, savedLookup, known);
                        result.ReadBy = name;
                        return Ok(ForBusiness(result, business));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        _logger.LogWarning(ex, "{Model} couldn't read the receipt", choice);
                        failure = ex is Mercurius.Services.ReceiptOcrException ocr ? ocr.Message
                            : ex is OperationCanceledException ? $"{name} took too long to answer."
                            : ex is Anthropic.Exceptions.AnthropicApiException api && (int)api.StatusCode is 401 or 403
                                ? "Anthropic refused the API key. Check it in Settings → Receipt reader."
                            : $"{name} couldn't be reached. Check the connection and try again.";
                    }
                }
                if (!_receiptOcr.IsConfigured)
                    return UnprocessableEntity(new { error = failure });
            }

            try
            {
                var text = await _receiptOcr.ReadTextAsync(image, ct);
                var matched = Mercurius.Services.ReceiptLineMatcher.Match(text, products,
                    savedLookup.Where(k => known.ContainsKey(k.Value)).ToDictionary(k => k.Key, k => known[k.Value]));
                matched.ReadBy = failure == null ? "Google Cloud Vision" : $"Google Cloud Vision ({failure})";
                return Ok(ForBusiness(matched, business));
            }
            catch (Mercurius.Services.ReceiptOcrNotConfiguredException)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { error = "Receipt scanning isn't set up yet. Choose a model and add its key in Settings → Receipt reader." });
            }
            catch (Mercurius.Services.ReceiptOcrException ex)
            {
                return UnprocessableEntity(new { error = ex.Message });
            }
            catch (HttpRequestException)
            {
                return StatusCode(StatusCodes.Status502BadGateway,
                    new { error = "Google Cloud Vision couldn't be reached. Check the connection and try again." });
            }
        }

        // Whatever the reader answered, a business that doesn't keep batch numbers and expiry dates isn't given them.
        private static ReceiptScanResponseDto ForBusiness(ReceiptScanResponseDto result, Mercurius.Services.TenantBusiness business)
        {
            if (business.TracksExpiry) return result;
            foreach (var suggestion in result.Suggestions) (suggestion.BatchNumber, suggestion.ExpiryDate) = (null, null);
            foreach (var line in result.Unmatched) (line.BatchNumber, line.ExpiryDate) = (null, null);
            return result;
        }

        private static bool IsSupportedReceiptImage(byte[] image) =>
            image.Length >= 12 &&
            (image[0] == 0xff && image[1] == 0xd8 && image[2] == 0xff
             || image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4e && image[3] == 0x47
             || image[0] == 0x52 && image[1] == 0x49 && image[2] == 0x46 && image[3] == 0x46
                && image[8] == 0x57 && image[9] == 0x45 && image[10] == 0x42 && image[11] == 0x50);

        [HttpGet]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_LIST)]
        public ActionResult<ListResultDto<ShipmentListItemDto>> Get(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var shipments = _unitOfWork.Query<ShipmentArrival>().Where(s => s.IsActive).OrderByDescending(s => s.ShipmentArrivalDate).ThenByDescending(s => s.Id).ToList();

            var statusIds = shipments.Select(s => s.ShipmentArrivalStatusId).Distinct().ToList();
            var statusLookup = _unitOfWork.Query<ShipmentArrivalStatus>().Where(s => statusIds.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Name ?? string.Empty);

            var supplierIds = shipments.Where(s => s.SupplierId.HasValue).Select(s => s.SupplierId!.Value).Distinct().ToList();
            var supplierLookup = _unitOfWork.Query<Supplier>().Where(s => supplierIds.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Name ?? string.Empty);

            var orderIds = shipments.Where(s => s.PurchaseOrderId.HasValue).Select(s => s.PurchaseOrderId!.Value).Distinct().ToList();
            var orderNumbers = _unitOfWork.Query<PurchaseOrder>().Where(o => orderIds.Contains(o.Id)).ToDictionary(o => o.Id, o => o.OrderNumber);

            var shipmentIds = shipments.Select(s => s.Id).ToList();
            var unitsByShipment = _unitOfWork.Query<ShipmentArrivalItem>().Where(i => shipmentIds.Contains(i.ShipmentArrivalId))
                .GroupBy(i => i.ShipmentArrivalId).Select(g => new { g.Key, Units = g.Sum(i => i.ItemCount) })
                .ToDictionary(x => x.Key, x => x.Units);

            var items = shipments.Select(s => new ShipmentListItemDto
            {
                UnitsReceived = unitsByShipment.TryGetValue(s.Id, out var units) ? units : 0m,
                Id = s.Id,
                StatusName = statusLookup.TryGetValue(s.ShipmentArrivalStatusId, out var sn) ? sn : "Unknown",
                Date = s.ShipmentArrivalDate,
                SupplierName = s.SupplierId.HasValue && supplierLookup.TryGetValue(s.SupplierId.Value, out var n) ? n : string.Empty,
                TrackingNumber = s.TrackingNumber ?? string.Empty,
                PurchaseOrderId = s.PurchaseOrderId,
                PurchaseOrderNumber = orderNumbers.GetValueOrDefault(s.PurchaseOrderId ?? 0) ?? string.Empty
            }).ToList();
            return Ok(new ListResultDto<ShipmentListItemDto> { Items = items, Total = items.Count });
        }

        [HttpGet("{id:int}")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_VIEW)]
        public async Task<ActionResult<ShipmentDetailDto>> GetDetail(int id, CancellationToken ct = default)
        {
            var shipment = await _unitOfWork.Repository<ShipmentArrival>().GetByIdAsync(id, ct);
            if (shipment is not { IsActive: true }) return NotFound(); // also one that was taken back (AddedStock)

            var status = await _unitOfWork.Repository<ShipmentArrivalStatus>().GetByIdAsync(shipment.ShipmentArrivalStatusId, ct);
            var supplier = shipment.SupplierId is int supplierId ? await _unitOfWork.Repository<Supplier>().GetByIdAsync(supplierId, ct) : null;
            var order = shipment.PurchaseOrderId is int orderId ? await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(orderId, ct) : null;
            var location = await _unitOfWork.Repository<Location>().GetByIdAsync(shipment.LocationId, ct);

            var lines = _unitOfWork.Query<ShipmentArrivalItem>().Where(i => i.ShipmentArrivalId == id).OrderBy(i => i.Id).ToList();
            var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
            var products = _unitOfWork.Query<Product>().Where(p => productIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Name, p.ProductCode }).ToDictionary(p => p.Id);
            var batches = lines.Count > 0 && (await Mercurius.Services.TenantBusiness.OfAsync(_unitOfWork, User, ct)).TracksExpiry
                ? Mercurius.Services.StockReceiving.BatchesByLine(_unitOfWork, shipment, lines) : new();
            var seesCost = Can(Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_VIEW_COSTPRICE);
            var seesPrice = Can(Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_VIEW_SALESPRICE);

            return Ok(new ShipmentDetailDto
            {
                Id = shipment.Id,
                StatusName = status?.Name ?? "Unknown",
                Date = shipment.ShipmentArrivalDate,
                SupplierName = supplier?.Name ?? string.Empty,
                LocationName = location?.Name ?? string.Empty,
                RecordedBy = Mercurius.Services.StaffNames.Of(_unitOfWork, new[] { shipment.CreatedBy }).GetValueOrDefault(shipment.CreatedBy) ?? string.Empty,
                TrackingNumber = shipment.TrackingNumber ?? string.Empty,
                Notes = shipment.Notes ?? string.Empty,
                PurchaseOrderId = order?.Id,
                PurchaseOrderNumber = order?.OrderNumber ?? string.Empty,
                Items = lines.Select(l =>
                {
                    var product = products.GetValueOrDefault(l.ProductId);
                    var (batchNumber, expiry) = batches.GetValueOrDefault(l.Id);
                    return new ShipmentLineDto
                    {
                        ProductId = l.ProductId,
                        ProductName = product?.Name ?? string.Empty,
                        ProductCode = product?.ProductCode ?? string.Empty,
                        Quantity = l.ItemCount,
                        UnitCost = seesCost ? l.CostPrice : null,
                        UnitSalePrice = seesPrice ? l.SalesPrice : null,
                        BatchNumber = batchNumber,
                        ExpiryDate = expiry
                    };
                }).ToList()
            });
        }

        private bool Can(string permission) => User.HasClaim(Mercurius.Common.Constants.MercuriusClaimTypes.AccessPages, permission);

        [HttpGet("suppliers")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_CREATE)]
        public ActionResult<List<SupplierOptionDto>> GetSuppliers()
        {
            var items = _unitOfWork.Query<Supplier>().Where(s => s.IsActive).OrderBy(s => s.Name)
                .Select(s => new SupplierOptionDto { Id = s.Id, Name = s.Name ?? string.Empty }).ToList();
            return Ok(items);
        }

        [HttpGet("purchase-orders")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_CREATE)]
        public ActionResult<List<PurchaseOrderOptionDto>> GetPurchaseOrders()
        {
            var orders = _unitOfWork.Query<PurchaseOrder>()
                .Where(po => Mercurius.Services.StockReceiving.ReceivablePurchaseOrderStatuses.Contains(po.Status))
                .OrderByDescending(po => po.OrderDate).ToList();
            var supplierIds = orders.Select(o => o.SupplierId).Distinct().ToList();
            var supplierLookup = _unitOfWork.Query<Supplier>().Where(s => supplierIds.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Name ?? string.Empty);

            var items = orders.Select(o => new PurchaseOrderOptionDto
            {
                Id = o.Id,
                OrderNumber = o.OrderNumber,
                OrderDate = o.OrderDate,
                SupplierId = o.SupplierId,
                SupplierName = supplierLookup.TryGetValue(o.SupplierId, out var n) ? n : string.Empty
            }).ToList();
            return Ok(items);
        }

        [HttpGet("statuses")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_CREATE)]
        public ActionResult<List<ShipmentStatusDto>> GetStatuses() =>
            Ok(_unitOfWork.Query<ShipmentArrivalStatus>().Where(s => s.IsActive).OrderBy(s => s.Id)
                .Select(s => new ShipmentStatusDto { Id = s.Id, Name = s.Name ?? string.Empty }).ToList());

        // What a purchase order still expects: its lines, with what's already arrived, ready to be
        // filled in with what the delivery actually holds. Prices start at the order's estimate and
        // the product's current sale price.
        [HttpGet("purchase-orders/{id:int}/lines")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_CREATE)]
        public async Task<ActionResult<List<ReceivableLineDto>>> GetPurchaseOrderLines(int id, CancellationToken ct = default)
        {
            var order = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(id, ct);
            if (order == null) return NotFound();

            var lines = _unitOfWork.Query<PurchaseOrderItem>().Where(l => l.PurchaseOrderId == id).ToList();
            var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
            var products = _unitOfWork.Query<Product>().Where(p => productIds.Contains(p.Id)).ToDictionary(p => p.Id);

            return Ok(lines.Where(l => products.ContainsKey(l.ProductId)).Select(l =>
            {
                var product = products[l.ProductId];
                return new ReceivableLineDto
                {
                    ProductId = product.Id,
                    ProductName = product.Name ?? string.Empty,
                    ProductCode = product.ProductCode ?? string.Empty,
                    Ordered = l.Quantity,
                    AlreadyReceived = l.ReceivedQuantity ?? 0m,
                    UnitCost = l.EstimatedUnitCost ?? product.CurrentCostPrice ?? 0m,
                    UnitSalePrice = product.CurrentSalePrice ?? 0m
                };
            }).ToList());
        }

        // Products to add to a delivery that isn't against a purchase order (or isn't on it). code: a scanned barcode or SKU, matched exactly.
        [HttpGet("products")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_CREATE)]
        public ActionResult<List<ReceivableProductDto>> SearchProducts(string? search = null, string? code = null)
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
            return Ok(query.OrderBy(p => p.Name).Take(30).Select(p => new ReceivableProductDto
            {
                Id = p.Id,
                Name = p.Name ?? string.Empty,
                ProductCode = p.ProductCode ?? string.Empty,
                UnitCost = p.CurrentCostPrice ?? 0m,
                UnitSalePrice = p.CurrentSalePrice ?? 0m
            }).ToList());
        }

        [HttpPost]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.SHIPMENT_CREATE)]
        public Task<IActionResult> Create(CreateShipmentRequest request, CancellationToken ct = default) =>
            Mercurius.Services.ConcurrencyRetry.RunAsync(_unitOfWork, () => CreateShipmentAsync(request, ct), ct);

        private async Task<IActionResult> CreateShipmentAsync(CreateShipmentRequest request, CancellationToken ct)
        {
            // The same form submitted twice (a double click, a retry after a lost response) is one shipment.
            if (request.SyncId is Guid syncId && syncId != Guid.Empty)
            {
                var existing = (await _unitOfWork.Repository<ShipmentArrival>().FindAsync(s => s.SyncId == syncId, ct)).FirstOrDefault();
                if (existing != null) return Ok(new { id = existing.Id });
            }

            var locationId = await Mercurius.Services.CurrentLocation.GetIdAsync(_unitOfWork, User);

            var statusId = request.StatusId ?? PendingStatusId;
            if (!_unitOfWork.Query<ShipmentArrivalStatus>().Any(s => s.Id == statusId))
            {
                return BadRequest(new { error = "Choose a valid status." });
            }

            // Stock arrives with a shipment recorded as Received, and only with one: a pending, delayed or
            // damaged shipment has put nothing on the shelf. Recording "Received" without saying what
            // arrived used to be allowed, and quietly changed no stock.
            var items = request.Items ?? new List<ShipmentItemRequest>();
            var receiving = statusId == ReceivedStatusId;
            if (!receiving && items.Count > 0)
            {
                return BadRequest(new { error = "Only a shipment with the status Received can add stock. Change the status, or remove the items." });
            }
            if (receiving)
            {
                var problem = Mercurius.Services.StockReceiving.Validate(items);
                if (problem != null) return BadRequest(new { error = problem });
            }

            if (request.SupplierId is int supplierId && supplierId > 0 && !_unitOfWork.Query<Supplier>().Any(s => s.Id == supplierId))
            {
                return BadRequest(new { error = "That supplier wasn't found." });
            }

            PurchaseOrder? purchaseOrder = null;
            if (request.PurchaseOrderId is int poId)
            {
                purchaseOrder = await _unitOfWork.Repository<PurchaseOrder>().GetByIdAsync(poId, ct);
                if (purchaseOrder == null) return BadRequest(new { error = "That purchase order wasn't found." });
                if (receiving && !Mercurius.Services.StockReceiving.ReceivablePurchaseOrderStatuses.Contains(purchaseOrder.Status))
                {
                    return BadRequest(new { error = "That purchase order can't be received against: it isn't approved yet, or has already been received in full." });
                }
            }

            var arrivedAt = request.ArrivalDate?.ToUniversalTime() ?? DateTime.UtcNow;
            var shipment = new ShipmentArrival
            {
                SyncId = request.SyncId is Guid sid && sid != Guid.Empty ? sid : null,
                SupplierId = request.SupplierId,
                PurchaseOrderId = request.PurchaseOrderId,
                TrackingNumber = request.TrackingNumber ?? string.Empty,
                Notes = request.Notes ?? string.Empty,
                ShipmentArrivalStatusId = statusId,
                // The (UTC) start of the day the user picked, else now.
                ShipmentArrivalDate = arrivedAt,
                LocationId = locationId,
                CreatedDate = DateTime.UtcNow,
                CreatedBy = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : Guid.Empty,
                IsActive = true
            };

            // One transaction: the shipment, its lines, the stock and batches, and the purchase order
            // moving on either all happen or none do.
            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                await _unitOfWork.Repository<ShipmentArrival>().AddAsync(shipment, ct);
                await _unitOfWork.SaveChangesAsync(ct);

                if (receiving)
                {
                    var error = await _stockReceiving.ReceiveAsync(_unitOfWork, shipment, purchaseOrder, items, arrivedAt, ct);
                    if (error != null)
                    {
                        await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                        return BadRequest(new { error });
                    }

                    // Teach the receipt reader this supplier's wording for what staff confirmed.
                    var savedIds = items.Select(i => i.ProductId).ToHashSet();
                    var matches = (request.ReceiptMatches ?? new()).Where(m => savedIds.Contains(m.ProductId)).ToList();
                    if (matches.Count > 0)
                    {
                        await _receiptNames.LearnAsync(shipment.SupplierId, matches, ct);
                        await _unitOfWork.SaveChangesAsync(ct);
                    }
                }
                await _unitOfWork.CommitTransactionAsync(ct);
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }
            return Ok(new { id = shipment.Id });
        }
    }
}
