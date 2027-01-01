using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Common;
using Mercurius.Shared.Products;
using Mercurius.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Net.Codecrete.QrCodeGenerator;

namespace Mercurius.Controllers.Api
{
    // Products for the Blazor WASM client — full parity with the MVC ProductsController: barcode,
    // per-category custom fields, photo upload, QR code, and CSV import. Cookie-authenticated (the
    // WASM app is same-origin), tenant-isolated by MercuriusDbContext's global query filter.
    [ApiController]
    [Route("api/products")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PRODUCTS_INDEX)]
    public class ProductsApiController : ControllerBase
    {
        private static readonly string[] AllowedImageExtensions = { ".png", ".jpg", ".jpeg" };
        private const long MaxImageBytes = 5 * 1024 * 1024;
        private const long MaxImportBytes = 20 * 1024 * 1024;

        private readonly IUnitOfWork _unitOfWork;
        private readonly Mercurius.Services.ImportJobTracker _importJobTracker;
        private readonly Mercurius.Services.ProductImportQueue _importQueue;
        private readonly Mercurius.Services.ProductImageStore _images;
        private readonly BatchPricingService _batchPricing;

        public ProductsApiController(IUnitOfWork unitOfWork,
            Mercurius.Services.ImportJobTracker importJobTracker, Mercurius.Services.ProductImportQueue importQueue,
            Mercurius.Services.ProductImageStore images, BatchPricingService batchPricing)
        {
            _unitOfWork = unitOfWork;
            _images = images;
            _batchPricing = batchPricing;
            _importJobTracker = importJobTracker;
            _importQueue = importQueue;
        }

        // ------------------------------------------------------------------ list

        // code: a scanned barcode or SKU, matched exactly. supplierId: usually bought from this one; 0 for the items without a supplier.
        // Without a sort, what a search finds best comes first (ProductTextSearch).
        [HttpGet]
        public ActionResult<ProductListResultDto> Get(
            string? search = null,
            string? code = null,
            int? categoryId = null,
            int? supplierId = null,
            int page = 1,
            int pageSize = 25,
            string? sort = null,
            bool desc = false,
            bool lowStock = false,
            bool activeOnly = false,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 25;
            if (pageSize > 200) pageSize = 200;

            var query = _unitOfWork.Query<Product>();
            if (activeOnly) query = query.Where(p => p.IsActive);
            if (categoryId.HasValue && categoryId.Value > 0)
            {
                query = query.Where(p => p.ProductCategoryId == categoryId.Value);
            }
            if (supplierId.HasValue) query = query.FromSupplier(supplierId.Value);

            // Active items at or below their low-stock level (GCash items have no stock).
            if (lowStock)
            {
                query = query.Where(p => p.IsActive && (p.GCashKind == null || p.GCashKind == 0) && p.CurrentStock <= p.LowStockCount);
            }

            var found = query.Search(search, code, categories: true);
            var total = found.Count();
            var seesCost = User.SeesCost();
            // Decimal sort keys are cast to double: SQLite can't ORDER BY a decimal column at
            // all (NotSupportedException), and the precision lost is irrelevant for ordering.
            IOrderedQueryable<Product> ordered = (sort ?? string.Empty).ToLowerInvariant() switch
            {
                "code" => desc ? found.OrderByDescending(p => p.ProductCode) : found.OrderBy(p => p.ProductCode),
                "cost" when seesCost => desc ? found.OrderByDescending(p => (double?)p.CurrentCostPrice) : found.OrderBy(p => (double?)p.CurrentCostPrice),
                "price" => desc ? found.OrderByDescending(p => (double?)p.CurrentSalePrice) : found.OrderBy(p => (double?)p.CurrentSalePrice),
                "stock" => desc ? found.OrderByDescending(p => (double)p.CurrentStock) : found.OrderBy(p => (double)p.CurrentStock),
                "status" => desc ? found.OrderByDescending(p => p.IsActive) : found.OrderBy(p => p.IsActive),
                "" => found,
                _ => desc ? found.OrderByDescending(p => p.Name) : found.OrderBy(p => p.Name)
            };
            var pageItems = ordered.ThenBy(p => p.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            var categoryIds = pageItems.Where(p => p.ProductCategoryId.HasValue)
                .Select(p => p.ProductCategoryId!.Value).Distinct().ToList();
            var categoryLookup = _unitOfWork.Query<ProductCategory>().Where(c => categoryIds.Contains(c.Id))
                .Select(c => new { c.Id, c.Name, c.SupplierId }).ToDictionary(c => c.Id);
            var suppliers = UsualSuppliers.Names(_unitOfWork);

            var items = pageItems.Select(p =>
            {
                var category = categoryLookup.GetValueOrDefault(p.ProductCategoryId ?? 0);
                return new ProductListItemDto
                {
                    Id = p.Id,
                    ProductCode = p.ProductCode ?? string.Empty,
                    Barcode = p.Barcode,
                    Name = p.Name ?? string.Empty,
                    GenericNotInName = GenericNames.NotInName(p.Name, p.GenericName),
                    Category = category?.Name,
                    Supplier = suppliers.GetValueOrDefault(p.SupplierId ?? category?.SupplierId ?? 0),
                    Stock = p.CurrentStock,
                    CostPrice = seesCost ? p.CurrentCostPrice : null,
                    SalePrice = p.CurrentSalePrice,
                    LowStockCount = p.LowStockCount,
                    IsActive = p.IsActive,
                    GCashKind = p.GCashKind
                };
            }).ToList();

            return Ok(new ProductListResultDto { Items = items, Total = total });
        }

        // ------------------------------------------------------------------ create / read / update

        [HttpPost]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PRODUCTS_CREATE)]
        public async Task<IActionResult> Create(CreateProductRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "The item's name is required." });
            var noSku = string.IsNullOrWhiteSpace(request.ProductCode);
            if (noSku && NewItems.AlreadyHere(_unitOfWork, request.Name) is string problem) return Conflict(new { error = problem });
            if (!UsualSuppliers.Exists(_unitOfWork, request.SupplierId)) return BadRequest(new { error = UsualSuppliers.NotFound });

            var product = new Product
            {
                ProductCode = noSku ? TemporarySku.New() : request.ProductCode.Trim(),
                Barcode = NormalizeBarcode(request.Barcode),
                Name = request.Name.Trim(),
                Description = request.Description ?? string.Empty,
                ProductCategoryId = request.ProductCategoryId,
                SupplierId = UsualSuppliers.Chosen(request.SupplierId, null),
                CurrentCostPrice = request.CurrentCostPrice,
                MarkUpPercentage = request.MarkUpPercentage,
                CurrentSalePrice = request.CurrentSalePrice,
                WholesalePrice = request.WholesalePrice,
                GCashKind = request.GCashKind,
                LeadTimeDays = request.LeadTimeDays,
                LowStockCount = request.LowStockCount,
                Note = request.Note ?? string.Empty,
                CustomWarning = string.Empty,
                Model = string.Empty,
                ImageFilename = string.Empty,
                IsActive = true,
                CreateDate = DateTime.UtcNow,
                CreatedBy = CurrentUserId
            };
            SetGenericName(product, "", request.GenericName ?? InCategoryField(product, request.CustomFieldValues), request.BrandName);
            await _unitOfWork.Repository<Product>().AddAsync(product, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            await SaveCustomFieldsAsync(product.Id, product.ProductCategoryId, request.CustomFieldValues, ct);
            return Ok(new CreatedProductDto { Id = product.Id, ProductCode = product.ProductCode });
        }

        [HttpGet("{id:int}")]
        public async Task<ActionResult<ProductDetailDto>> GetDetail(int id, CancellationToken ct = default)
        {
            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(id, ct);
            if (product == null) return NotFound();

            var category = _unitOfWork.Query<ProductCategory>().Where(c => c.Id == product.ProductCategoryId).Select(c => new { c.Name, c.SupplierId }).FirstOrDefault();
            var usualSupplier = product.SupplierId ?? category?.SupplierId;
            var seesCost = User.SeesCost();

            return Ok(new ProductDetailDto
            {
                Id = product.Id,
                ProductCode = product.ProductCode ?? string.Empty,
                Barcode = product.Barcode,
                Name = product.Name ?? string.Empty,
                GenericName = product.GenericName,
                BrandName = product.BrandName,
                Description = product.Description,
                ProductCategoryId = product.ProductCategoryId,
                CategoryName = category?.Name,
                SupplierId = product.SupplierId,
                SupplierName = _unitOfWork.Query<Supplier>().Where(s => s.Id == usualSupplier).Select(s => s.Name).FirstOrDefault(),
                CostHidden = !seesCost,
                CurrentCostPrice = seesCost ? product.CurrentCostPrice : null,
                MarkUpPercentage = seesCost ? product.MarkUpPercentage : 0,
                CurrentSalePrice = product.CurrentSalePrice,
                WholesalePrice = product.WholesalePrice,
                GCashKind = product.GCashKind,
                LeadTimeDays = product.LeadTimeDays,
                CurrentStock = product.CurrentStock,
                LowStockCount = product.LowStockCount,
                Note = product.Note,
                Model = product.Model,
                CustomWarning = product.CustomWarning,
                IsActive = product.IsActive,
                DetailsVersion = product.DetailsVersion,
                SyncsFromLoyverse = Mercurius.Services.Loyverse.LoyverseSyncService.IsConnected(_unitOfWork),
                ImageUrl = string.IsNullOrWhiteSpace(product.ImageFilename) ? null : Mercurius.Services.ProductImageStore.Url(product.TenantId, product.ImageFilename),
                CreateDate = product.CreateDate,
                UpdatedDate = product.UpdatedDate,
                CustomFields = product.ProductCategoryId.HasValue
                    ? LoadCustomFields(product.ProductCategoryId.Value, product.Id)
                    : new List<ProductCustomFieldDto>()
            });
        }

        [HttpPut("{id:int}")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PRODUCTS_EDIT)]
        public Task<IActionResult> Update(int id, UpdateProductRequest request, CancellationToken ct = default) =>
            ConcurrencyRetry.RunAsync(_unitOfWork, () => UpdateProductAsync(id, request, ct), ct);

        private async Task<IActionResult> UpdateProductAsync(int id, UpdateProductRequest request, CancellationToken ct)
        {
            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(id, ct);
            if (product == null) return NotFound();

            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.ProductCode))
            {
                return BadRequest(new { error = "Name and SKU are required." });
            }
            if (!UsualSuppliers.Exists(_unitOfWork, request.SupplierId)) return BadRequest(new { error = UsualSuppliers.NotFound });

            if (ChangedSince(product, request.BaseDetailsVersion) is { } conflict) return conflict;

            var oldName = product.Name;
            product.ProductCode = request.ProductCode.Trim();
            product.Barcode = NormalizeBarcode(request.Barcode);
            product.Name = request.Name.Trim();
            product.Description = request.Description ?? string.Empty;
            product.ProductCategoryId = request.ProductCategoryId;
            product.SupplierId = UsualSuppliers.Chosen(request.SupplierId, product.SupplierId);
            SetGenericName(product, oldName, request.GenericName ?? InCategoryField(product, request.CustomFieldValues), request.BrandName);
            product.CurrentCostPrice = request.CurrentCostPrice;
            product.MarkUpPercentage = request.MarkUpPercentage;
            if (request.BaseSalePrice is not decimal shown)
            {
                product.CurrentSalePrice = request.CurrentSalePrice;
            }
            else if (shown != (request.CurrentSalePrice ?? 0))
            {
                await SetSalePriceAsync(product, request.CurrentSalePrice, ct);
            }
            product.WholesalePrice = request.WholesalePrice;
            product.GCashKind = request.GCashKind ?? product.GCashKind;
            product.LeadTimeDays = request.LeadTimeDays;
            product.LowStockCount = request.LowStockCount;
            product.Note = request.Note ?? string.Empty;
            // IsActive=false is this app's "delete" (soft) — the MVC Delete hard-deleted, which
            // fails once any invoice/batch references the product anyway (FKs are Restrict).
            product.IsActive = request.IsActive;
            product.DetailsVersion++;
            product.UpdatedDate = DateTime.UtcNow;
            product.UpdatedBy = CurrentUserId;

            await _unitOfWork.Repository<Product>().UpdateAsync(product, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            await SaveCustomFieldsAsync(product.Id, product.ProductCategoryId, request.CustomFieldValues, ct);
            return Ok();
        }

        // The same page for staff who may change only part of a product: PRODUCTS_EDIT_DETAILS, PRODUCTS_EDIT_PRICE or both.
        // What they may not change, such as the cost, isn't in the request at all, so it can't be cleared by mistake.
        [HttpPut("{id:int}/details")]
        public Task<IActionResult> UpdateDetails(int id, UpdateProductDetailsRequest request, CancellationToken ct = default) =>
            ConcurrencyRetry.RunAsync(_unitOfWork, () => UpdateDetailsAsync(id, request, ct), ct);

        private async Task<IActionResult> UpdateDetailsAsync(int id, UpdateProductDetailsRequest request, CancellationToken ct)
        {
            if (request.Details != null && !Can(ModuleRegistry.Pages.PRODUCTS_EDIT_DETAILS)) return Forbid();
            if (request.SalePrice != null && !Can(ModuleRegistry.Pages.PRODUCTS_EDIT_PRICE)) return Forbid();
            if (request.Details == null && request.SalePrice == null) return BadRequest(new { error = "There is nothing to change." });
            if (request.SalePrice < 0) return BadRequest(new { error = "The sale price can't be below zero." });

            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(id, ct);
            if (product == null) return NotFound();
            if (request.Details is { } edit)
            {
                if (string.IsNullOrWhiteSpace(edit.Name)) return BadRequest(new { error = "The item's name is required." });
                if (edit.Barcode?.Trim().Length > ScannedCode.MaxLength) return BadRequest(new { error = BarcodeTooLong });
                if (edit.LowStockCount < 0) return BadRequest(new { error = "The low stock warning can't be below zero." });
                if (edit.ProductCategoryId is int category && !_unitOfWork.Query<ProductCategory>().Any(c => c.Id == category))
                {
                    return BadRequest(new { error = "That category doesn't exist." });
                }
                if (!UsualSuppliers.Exists(_unitOfWork, edit.SupplierId)) return BadRequest(new { error = UsualSuppliers.NotFound });
            }
            if (ChangedSince(product, request.BaseDetailsVersion) is { } conflict) return conflict;

            if (request.Details is { } details)
            {
                var oldName = product.Name;
                product.Name = details.Name.Trim();
                product.Barcode = NormalizeBarcode(details.Barcode);
                product.ProductCategoryId = details.ProductCategoryId;
                product.SupplierId = UsualSuppliers.Chosen(details.SupplierId, product.SupplierId);
                SetGenericName(product, oldName, details.GenericName, details.BrandName);
                product.Description = details.Description ?? string.Empty;
                product.Note = details.Note ?? string.Empty;
                product.LowStockCount = details.LowStockCount;
            }
            if (request.SalePrice is decimal price)
            {
                await SetSalePriceAsync(product, price, ct);
                // Worked out here: the person may not see the cost it is based on.
                if (product.CurrentCostPrice is decimal cost && cost > 0) product.MarkUpPercentage = Math.Round((price / cost - 1) * 100, 2);
            }
            product.DetailsVersion++;
            product.UpdatedDate = DateTime.UtcNow;
            product.UpdatedBy = CurrentUserId;
            await _unitOfWork.Repository<Product>().UpdateAsync(product, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok();
        }

        // A scanned barcode no item had yet, for the item someone picked. Saving the same one again changes nothing, so it can wait in the
        // Outbox. PRODUCTS_SAVE_BARCODE only gives a barcode to an item that has none; replacing one is editing the item.
        [HttpPut("{id:int}/barcode")]
        public Task<IActionResult> SaveBarcode(int id, SaveBarcodeRequest request, CancellationToken ct = default) =>
            ConcurrencyRetry.RunAsync(_unitOfWork, () => SaveBarcodeAsync(id, request, ct), ct);

        private async Task<IActionResult> SaveBarcodeAsync(int id, SaveBarcodeRequest request, CancellationToken ct)
        {
            var mayReplace = Can(ModuleRegistry.Pages.PRODUCTS_EDIT_DETAILS);
            if (!mayReplace && !Can(ModuleRegistry.Pages.PRODUCTS_SAVE_BARCODE)) return Forbid();
            if (NormalizeBarcode(request.Barcode) is not { } barcode) return BadRequest(new { error = "There is no barcode to save." });
            if (barcode.Length > ScannedCode.MaxLength) return BadRequest(new { error = BarcodeTooLong });

            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(id, ct);
            if (product == null || !product.IsActive) return NotFound(new { error = "This item is no longer in the catalog." });
            if (ScannedCode.SameBarcode(product.Barcode, barcode)) return Ok();

            // On two items (or as the SKU of another) the till couldn't tell which one was scanned.
            var other = _unitOfWork.Query<Product>().Where(p => p.IsActive && p.Id != id).WithCode(barcode).Select(p => p.Name).FirstOrDefault();
            if (other != null) return Conflict(new { error = $"{barcode} is already saved on \"{other}\"." });

            if (!string.IsNullOrWhiteSpace(product.Barcode))
            {
                if (request.Replaces == null || !ScannedCode.SameBarcode(product.Barcode, request.Replaces))
                {
                    return Conflict(new { error = $"\"{product.Name}\" already has the barcode {product.Barcode}." });
                }
                if (!mayReplace) return Forbid();
            }

            product.Barcode = barcode;
            product.DetailsVersion++;
            product.UpdatedDate = DateTime.UtcNow;
            product.UpdatedBy = CurrentUserId;
            await _unitOfWork.Repository<Product>().UpdateAsync(product, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return Ok();
        }

        // Both follow the item's name until somebody types something else.
        private void SetGenericName(Product product, string oldName, string? genericName, string? brandName)
        {
            GenericNameFields.FollowName(product, oldName,
                _unitOfWork.Query<ProductCategory>().Where(c => c.Id == product.ProductCategoryId).Select(c => c.Name).FirstOrDefault());
            if (genericName != null) product.GenericName = GenericNameFields.Typed(genericName);
            if (brandName != null) product.BrandName = GenericNameFields.Typed(brandName);
        }

        // Some categories have a field of their own for the generic name. Kept on the item as well: that is what searches look at.
        private string? InCategoryField(Product product, Dictionary<int, string?>? values)
        {
            if (values is not { Count: > 0 }) return null;
            var field = _unitOfWork.Query<CategoryField>().Where(f => f.CategoryId == product.ProductCategoryId && f.IsActive && f.FieldName == GenericNames.CategoryField)
                .Select(f => f.Id).FirstOrDefault();
            if (values.GetValueOrDefault(field) is { } typed && !string.IsNullOrWhiteSpace(typed)) return typed;
            var emptied = _unitOfWork.Query<ProductField>().Any(f => f.ProductId == product.Id && f.CategoryFieldId == field && f.IsActive && f.Value == product.GenericName);
            return emptied ? "" : null;
        }

        // A price someone typed. The till charges the batch's own price, so it has to reach the batches too: on the product alone,
        // the next sale would put the old price back.
        private async Task SetSalePriceAsync(Product product, decimal? price, CancellationToken ct)
        {
            product.CurrentSalePrice = price;
            if (price is decimal newPrice) await _batchPricing.RepriceAsync(_unitOfWork, product.Id, newPrice, ct);
        }

        // Someone else edited the details after this edit's author opened the product (very likely a
        // change queued offline, sent much later): don't overwrite theirs without them being told.
        private IActionResult? ChangedSince(Product product, int? baseDetailsVersion)
        {
            if (baseDetailsVersion is not int seen || seen == product.DetailsVersion) return null;
            var seesCost = User.SeesCost();
            var now = (seesCost ? $"cost {product.CurrentCostPrice:N2}, " : "") + $"price {product.CurrentSalePrice:N2}";
            return Conflict(new
            {
                error = $"\"{product.Name}\" was changed by someone else after you opened it (now: {now}).",
                currentDetailsVersion = product.DetailsVersion,
                currentName = product.Name,
                currentCostPrice = seesCost ? product.CurrentCostPrice : null,
                currentSalePrice = product.CurrentSalePrice
            });
        }

        [HttpGet("categories")]
        public ActionResult<List<Mercurius.Shared.Configuration.ProductCategoryDto>> GetCategoryOptions()
        {
            var items = _unitOfWork.Query<ProductCategory>().OrderBy(c => c.Name)
                .Select(c => new Mercurius.Shared.Configuration.ProductCategoryDto
                {
                    Id = c.Id, Name = c.Name ?? string.Empty, IsActive = c.IsActive, SupplierId = c.SupplierId, SupplierName = c.Supplier!.Name
                })
                .ToList();
            return Ok(items);
        }

        // Where an item can usually come from: for the list's filter and the product form.
        [HttpGet("suppliers")]
        public ActionResult<List<SupplierOptionDto>> GetSupplierOptions() =>
            Ok(_unitOfWork.Query<Supplier>().Where(s => s.IsActive).OrderBy(s => s.Name)
                .Select(s => new SupplierOptionDto { Id = s.Id, Name = s.Name ?? string.Empty }).ToList());

        // The custom field definitions for a category (with a product's values when productId is
        // given) — the product form reloads these when the category changes.
        [HttpGet("category-fields/{categoryId:int}")]
        public ActionResult<List<ProductCustomFieldDto>> GetCategoryFields(int categoryId, int? productId = null)
            => Ok(LoadCustomFields(categoryId, productId));

        // ------------------------------------------------------------------ photo / QR

        [HttpPost("{id:int}/photo")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PRODUCTS_EDIT)]
        [RequestSizeLimit(MaxImageBytes + 64 * 1024)]
        public async Task<IActionResult> UploadPhoto(int id, IFormFile? file, CancellationToken ct = default)
        {
            if (file == null || file.Length == 0) return BadRequest(new { error = "Choose an image to upload." });
            if (file.Length > MaxImageBytes) return BadRequest(new { error = "The image must be 5 MB or smaller." });
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!AllowedImageExtensions.Contains(ext)) return BadRequest(new { error = "Only PNG or JPG images are supported." });

            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(id, ct);
            if (product == null) return NotFound();

            // In this business's own photo folder (ProductImageStore), served only to its users.
            string storedName;
            await using (var stream = file.OpenReadStream())
            {
                storedName = await _images.SaveAsync(product.TenantId, stream, ext, ct);
            }

            product.ImageFilename = storedName;
            product.UpdatedDate = DateTime.UtcNow;
            product.UpdatedBy = CurrentUserId;
            await _unitOfWork.Repository<Product>().UpdateAsync(product, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            return Ok(new { imageUrl = Mercurius.Services.ProductImageStore.Url(product.TenantId, storedName) });
        }

        // Same payload as the MVC QRCode action (ProductCode + Name), as SVG.
        [HttpGet("{id:int}/qrcode")]
        public async Task<IActionResult> GetQrCode(int id, CancellationToken ct = default)
        {
            var product = await _unitOfWork.Repository<Product>().GetByIdAsync(id, ct);
            if (product == null) return NotFound();

            var qr = QrCode.EncodeText($"ProductCode:{product.ProductCode}|Name:{product.Name}", QrCode.Ecc.Medium);
            return File(System.Text.Encoding.UTF8.GetBytes(qr.ToSvgString(border: 4)), "image/svg+xml");
        }

        // ------------------------------------------------------------------ CSV import

        private int CurrentTenantId => int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var t) ? t : -1;

        // Queues the same background import the MVC Import page uses (ProductImportBackgroundService)
        // and returns a job id to poll.
        [HttpPost("import")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PRODUCTS_CREATE)]
        [RequestSizeLimit(MaxImportBytes + 64 * 1024)]
        public async Task<ActionResult<ProductImportStartedDto>> StartImport([FromServices] Mercurius.Services.Auditing.IAuditLogger audit,
            IFormFile? csvFile, [FromForm] bool updateExisting = false, CancellationToken ct = default)
        {
            if (csvFile == null || csvFile.Length == 0) return BadRequest(new { error = "Please select a CSV file to upload." });
            if (csvFile.Length > MaxImportBytes) return BadRequest(new { error = "The file must be 20 MB or smaller." });
            if (!Path.GetExtension(csvFile.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { error = "Please upload a CSV file." });
            }

            byte[] content;
            using (var ms = new MemoryStream())
            {
                await csvFile.CopyToAsync(ms, ct);
                content = ms.ToArray();
            }

            var jobId = Guid.NewGuid().ToString();
            var tenantId = int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var tid) ? tid : 0;
            if (tenantId <= 0) return Forbid();
            // The import itself runs without a signed-in person, so this is where the audit trail learns who it was.
            await audit.LogAsync(Mercurius.Services.Auditing.AuditActions.ImportStarted, $"Imported products from {csvFile.FileName}", ct: ct);
            var job = _importJobTracker.CreateJob(jobId);
            job.FileName = csvFile.FileName;
            job.TenantId = tenantId;
            await _importQueue.EnqueueAsync(new Mercurius.Services.ProductImportJob
            {
                JobId = jobId,
                FileContent = content,
                UpdateExisting = updateExisting,
                TenantId = tenantId,
                LocationId = await Mercurius.Services.CurrentLocation.GetIdAsync(_unitOfWork, User),
                UserId = CurrentUserId
            }, ct);

            return Ok(new ProductImportStartedDto { JobId = jobId });
        }

        [HttpGet("import/{jobId}")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PRODUCTS_CREATE)]
        public ActionResult<ProductImportStatusDto> GetImportStatus(string jobId)
        {
            var state = _importJobTracker.Get(jobId, CurrentTenantId);
            if (state == null) return NotFound();
            return Ok(new ProductImportStatusDto
            {
                Status = state.Status,
                Total = state.Total,
                Processed = state.Processed,
                Created = state.Created,
                Updated = state.Updated,
                Skipped = state.Skipped,
                StockAdjusted = state.StockAdjusted,
                Errors = state.Errors,
                Log = _importJobTracker.SnapshotLog(state),
                ErrorMessage = state.ErrorMessage
            });
        }

        // Separate from the status above because that one is polled every second, and a first
        // import has a line for every product.
        [HttpGet("import/{jobId}/report")]
        [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.PRODUCTS_CREATE)]
        public ActionResult<ProductImportReportDto> GetImportReport(string jobId)
        {
            var state = _importJobTracker.Get(jobId, CurrentTenantId);
            if (state == null || state.Status != "Completed") return NotFound();
            return Ok(new ProductImportReportDto
            {
                FileName = state.FileName,
                Source = state.Source,
                CompletedAt = state.CompletedAt,
                Total = state.Total,
                Lines = state.ReportLines
                    .OrderBy(l => Array.IndexOf(ProductImportResults.DisplayOrder, l.Result))
                    .ToList()
            });
        }

        // ------------------------------------------------------------------ helpers

        // PRODUCTS_EDIT covers every part of a product.
        private bool Can(string part) =>
            User.HasClaim(MercuriusClaimTypes.AccessPages, part) || User.HasClaim(MercuriusClaimTypes.AccessPages, ModuleRegistry.Pages.PRODUCTS_EDIT);

        private Guid CurrentUserId =>
            Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : Guid.Empty;

        private static readonly string BarcodeTooLong = $"A barcode can be {ScannedCode.MaxLength} characters at most.";

        private static string? NormalizeBarcode(string? barcode) =>
            string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();

        private List<ProductCustomFieldDto> LoadCustomFields(int categoryId, int? productId)
        {
            var fields = _unitOfWork.Query<CategoryField>()
                .Where(f => f.CategoryId == categoryId && f.IsActive)
                .OrderBy(f => f.SortOrder)
                .ToList();

            var values = productId.HasValue
                ? _unitOfWork.Query<ProductField>().Where(pf => pf.ProductId == productId.Value && pf.IsActive) // an edit leaves the old values behind, inactive
                    .ToList().GroupBy(pf => pf.CategoryFieldId).ToDictionary(g => g.Key, g => g.First().Value)
                : new Dictionary<int, string>();

            return fields.Select(f => new ProductCustomFieldDto
            {
                CategoryFieldId = f.Id,
                FieldName = f.FieldName ?? string.Empty,
                DisplayLabel = string.IsNullOrWhiteSpace(f.DisplayLabel) ? f.FieldName ?? string.Empty : f.DisplayLabel,
                FieldType = string.IsNullOrWhiteSpace(f.FieldType) ? "text" : f.FieldType,
                Options = (CategoryFieldsApiController.OptionsToDisplay(f.Options) ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                IsRequired = f.IsRequired,
                Value = values.TryGetValue(f.Id, out var v) ? v : null
            }).ToList();
        }

        // Mirrors ProductsController.SaveCustomFieldsAsync: replace this product's values with the
        // submitted ones, keeping only fields that belong to its current category (so values from
        // a previous category don't linger after a category change).
        private async Task SaveCustomFieldsAsync(int productId, int? categoryId, Dictionary<int, string?>? submitted, CancellationToken ct)
        {
            var repo = _unitOfWork.Repository<ProductField>();
            var existing = await repo.FindAsync(pf => pf.ProductId == productId, ct);
            foreach (var pf in existing)
            {
                await repo.DeleteAsync(pf.Id, ct);
            }

            if (categoryId.HasValue && submitted != null && submitted.Count > 0)
            {
                var validFieldIds = _unitOfWork.Query<CategoryField>()
                    .Where(f => f.CategoryId == categoryId.Value)
                    .Select(f => f.Id)
                    .ToHashSet();

                foreach (var (fieldId, value) in submitted)
                {
                    if (!validFieldIds.Contains(fieldId) || string.IsNullOrWhiteSpace(value)) continue;
                    await repo.AddAsync(new ProductField { ProductId = productId, CategoryFieldId = fieldId, Value = value.Trim() }, ct);
                }
            }

            await _unitOfWork.SaveChangesAsync(ct);
        }
    }
}
