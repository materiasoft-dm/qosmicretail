using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Loyverse;
using Microsoft.AspNetCore.DataProtection;

namespace Mercurius.Services.Loyverse
{
    public sealed class LoyverseSyncJob
    {
        public int TenantId { get; set; }
        public Guid UserId { get; set; }
        public int LocationId { get; set; }
        public bool UpdateStock { get; set; } = true;
        public bool ImportSales { get; set; } = true;
    }

    /// <summary>Progress of the sync, per tenant, kept in memory (a sync lives within one app run).</summary>
    public sealed class LoyverseSyncTracker
    {
        private readonly ConcurrentDictionary<int, LoyverseSyncStatusDto> _states = new();

        public bool TryStart(int tenantId)
        {
            var fresh = new LoyverseSyncStatusDto { Status = "Running", Stage = "Starting", StartedAt = DateTime.UtcNow };
            while (true)
            {
                if (_states.TryGetValue(tenantId, out var current))
                {
                    lock (current) { if (current.Status == "Running") return false; }
                    if (_states.TryUpdate(tenantId, fresh, current)) return true;
                }
                else if (_states.TryAdd(tenantId, fresh)) return true;
            }
        }

        public void Update(int tenantId, Action<LoyverseSyncStatusDto> change)
        {
            if (!_states.TryGetValue(tenantId, out var state)) return;
            lock (state) change(state);
        }

        public void Log(int tenantId, string message) => Update(tenantId, s =>
        {
            s.Log.Add($"{DateTime.UtcNow:HH:mm:ss}  {message}");
            if (s.Log.Count > 200) s.Log.RemoveAt(0);
        });

        public LoyverseSyncStatusDto Get(int tenantId)
        {
            if (!_states.TryGetValue(tenantId, out var s)) return new LoyverseSyncStatusDto();
            lock (s)
            {
                return new LoyverseSyncStatusDto
                {
                    Status = s.Status, Stage = s.Stage, ProductsCreated = s.ProductsCreated, ProductsUpdated = s.ProductsUpdated,
                    CategoriesCreated = s.CategoriesCreated, StockAdjusted = s.StockAdjusted, SalesImported = s.SalesImported,
                    SalesAlreadyThere = s.SalesAlreadyThere, SalesSkipped = s.SalesSkipped, Total = s.Total, Processed = s.Processed,
                    Error = s.Error, Log = s.Log.ToList(), StartedAt = s.StartedAt, CompletedAt = s.CompletedAt
                };
            }
        }
    }

    public sealed class LoyverseSyncQueue
    {
        private readonly Channel<LoyverseSyncJob> _channel = Channel.CreateUnbounded<LoyverseSyncJob>();
        public ValueTask EnqueueAsync(LoyverseSyncJob job, CancellationToken ct = default) => _channel.Writer.WriteAsync(job, ct);
        public IAsyncEnumerable<LoyverseSyncJob> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
    }

    public sealed class LoyverseSyncBackgroundService : BackgroundService
    {
        private readonly LoyverseSyncQueue _queue;
        private readonly LoyverseSyncService _sync;
        private readonly LoyverseSyncTracker _tracker;
        private readonly ILogger<LoyverseSyncBackgroundService> _logger;

        public LoyverseSyncBackgroundService(LoyverseSyncQueue queue, LoyverseSyncService sync, LoyverseSyncTracker tracker,
            ILogger<LoyverseSyncBackgroundService> logger)
        {
            _queue = queue; _sync = sync; _tracker = tracker; _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var job in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await _sync.RunAsync(job, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Loyverse sync failed");
                    _tracker.Log(job.TenantId, "Sync failed: " + ex.Message);
                    _tracker.Update(job.TenantId, s => { s.Status = "Failed"; s.Error = ex.Message; s.CompletedAt = DateTime.UtcNow; });
                }
            }
        }
    }

    /// <summary>
    /// Brings a Loyverse shop into Mercurius: categories, products (items and their variants), stock and
    /// recent sales. Safe to run again: a product is matched by its Loyverse variant id (kept as its
    /// SyncId) and updated; a sale by its receipt number and created once. Stock is set to Loyverse's count
    /// by recording an adjustment ("Migration from Loyverse"), so the Adjustments report explains it. Sales
    /// are history: they never touch stock, because Loyverse's count already includes them.
    /// </summary>
    public sealed class LoyverseSyncService
    {
        public const string Provider = "Loyverse";
        public const string TokenPurpose = "Mercurius.Integrations.Token";
        public const string StockInReason = "Migration from Loyverse";
        public const string StockOutReason = "Migration from Loyverse (decrease)";

        private readonly LoyverseClient _client;
        private readonly IServiceScopeFactory _scopes;
        private readonly LoyverseSyncTracker _tracker;
        private readonly IDataProtectionProvider _protection;

        public LoyverseSyncService(LoyverseClient client, IServiceScopeFactory scopes, LoyverseSyncTracker tracker, IDataProtectionProvider protection)
        {
            _client = client; _scopes = scopes; _tracker = tracker; _protection = protection;
        }

        public string Protect(string token) => _protection.CreateProtector(TokenPurpose).Protect(token);

        private string? Unprotect(string? protectedToken)
        {
            if (string.IsNullOrEmpty(protectedToken)) return null;
            try { return _protection.CreateProtector(TokenPurpose).Unprotect(protectedToken); }
            catch (CryptographicException) { return null; }
        }

        private (IServiceScope Scope, IUnitOfWork Uow) Open(int tenantId)
        {
            var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantScopeOverride>().UseTenant(tenantId);
            return (scope, scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
        }

        public async Task<string?> GetTokenAsync(int tenantId, CancellationToken ct)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
            {
                var setting = (await uow.Repository<IntegrationSetting>().FindAsync(s => s.Provider == Provider, ct)).FirstOrDefault();
                return Unprotect(setting?.ProtectedToken);
            }
        }

        public async Task RunAsync(LoyverseSyncJob job, CancellationToken ct)
        {
            var t = job.TenantId;
            var token = await GetTokenAsync(t, ct) ?? throw new InvalidOperationException("No Loyverse access token is saved.");

            _tracker.Update(t, s => s.Stage = "Reading products from Loyverse");
            var categories = await _client.GetAllAsync<LvCategory>(token, "categories", true, ct);
            var items = await _client.GetAllAsync<LvItem>(token, "items", true, ct);
            var inventory = await _client.GetAllAsync<LvStock>(token, "inventory", false, ct);
            var devices = await _client.GetAllAsync<LvDevice>(token, "pos_devices", false, ct);
            _tracker.Log(t, $"Loyverse has {items.Count} items, {categories.Count} categories, {inventory.Count} stock levels.");

            var categoryNames = categories.ToDictionary(c => c.Id, c => c.Name);
            var stock = new Dictionary<Guid, decimal>();
            foreach (var row in inventory) stock[row.VariantId] = stock.GetValueOrDefault(row.VariantId) + (row.InStock ?? 0);
            var products = BuildProducts(items, categoryNames, stock);

            _tracker.Update(t, s => { s.Stage = "Importing products"; s.Total = products.Count; s.Processed = 0; });
            foreach (var batch in products.Chunk(250))
            {
                await ImportProductsAsync(job, batch, ct);
                _tracker.Update(t, s => s.Processed += batch.Length);
            }
            _tracker.Log(t, "Products done.");

            var salesNote = "";
            if (job.ImportSales)
            {
                _tracker.Update(t, s => { s.Stage = "Reading sales from Loyverse"; s.Total = 0; s.Processed = 0; });
                var receipts = await _client.GetAllAsync<LvReceipt>(token, "receipts", false, ct, planLimit => _tracker.Log(t, planLimit));
                var deviceNames = devices.ToDictionary(d => d.Id, d => d.Name);
                var sales = receipts.Where(r => r.ReceiptType == "SALE" && r.CancelledAt == null && r.LineItems.Count > 0).ToList();
                var left = receipts.Count - sales.Count;
                _tracker.Log(t, $"{sales.Count} sales to import" + (left > 0 ? $" ({left} refunds or cancelled receipts are not imported yet)." : "."));
                _tracker.Update(t, s => { s.Stage = "Importing sales"; s.Total = sales.Count; });
                foreach (var batch in sales.Chunk(100))
                {
                    await ImportSalesAsync(job, batch, deviceNames, ct);
                    _tracker.Update(t, s => s.Processed += batch.Length);
                }
                salesNote = $", {_tracker.Get(t).SalesImported} sales";
            }

            var summary = $"{_tracker.Get(t).ProductsCreated + _tracker.Get(t).ProductsUpdated} products{salesNote}";
            await SaveResultAsync(t, summary, ct);
            _tracker.Log(t, "Finished: " + summary);
            _tracker.Update(t, s => { s.Status = "Completed"; s.Stage = "Done"; s.CompletedAt = DateTime.UtcNow; });
        }

        private async Task SaveResultAsync(int tenantId, string summary, CancellationToken ct)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
            {
                var setting = (await uow.Repository<IntegrationSetting>().FindAsync(s => s.Provider == Provider, ct)).FirstOrDefault();
                if (setting == null) return;
                setting.LastSyncUtc = DateTime.UtcNow;
                setting.LastSyncSummary = summary;
                await uow.Repository<IntegrationSetting>().UpdateAsync(setting, ct);
                await uow.SaveChangesAsync(ct);
            }
        }

        // ------------------------------------------------------------------ mapping

        internal sealed record ProductRow(Guid ExternalId, string Sku, string Name, string? Barcode, string? Category,
            decimal Cost, decimal Price, decimal? Stock, decimal LowStock, bool IsActive, string? Description);

        internal static List<ProductRow> BuildProducts(List<LvItem> items, Dictionary<string, string> categoryNames, Dictionary<Guid, decimal> stock)
        {
            var rows = new List<ProductRow>();
            foreach (var item in items)
            {
                foreach (var v in item.Variants)
                {
                    var store = v.Stores.FirstOrDefault();
                    var options = string.Join(" / ", new[] { v.Option1Value, v.Option2Value, v.Option3Value }.Where(o => !string.IsNullOrWhiteSpace(o)));
                    rows.Add(new ProductRow(
                        v.VariantId,
                        v.Sku ?? "",
                        item.ItemName + (options.Length > 0 ? $" ({options})" : ""),
                        v.Barcode,
                        item.CategoryId != null && categoryNames.TryGetValue(item.CategoryId, out var cn) ? cn : null,
                        v.Cost ?? 0,
                        store?.Price ?? v.DefaultPrice ?? 0,
                        item.TrackStock ? stock.GetValueOrDefault(v.VariantId) : null,
                        store?.LowStock ?? 0,
                        item.DeletedAt == null && v.DeletedAt == null,
                        item.Description));
                }
            }
            return rows;
        }

        // ------------------------------------------------------------------ products

        private async Task ImportProductsAsync(LoyverseSyncJob job, ProductRow[] batch, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var now = DateTime.UtcNow;
                var categories = uow.Query<ProductCategory>().ToList()
                    .GroupBy(c => c.Name.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
                var ids = batch.Select(p => p.ExternalId).ToList();
                var existing = uow.Query<Product>().Where(p => ids.Contains(p.SyncId)).ToList().ToDictionary(p => p.SyncId);
                var touched = new List<(Product Product, decimal Target)>();
                int created = 0, updated = 0, newCategories = 0;

                foreach (var row in batch)
                {
                    if (row.ExternalId == Guid.Empty || string.IsNullOrWhiteSpace(row.Name)) continue;

                    int? categoryId = null;
                    if (!string.IsNullOrWhiteSpace(row.Category))
                    {
                        var key = row.Category.Trim().ToLowerInvariant();
                        if (!categories.TryGetValue(key, out var category))
                        {
                            category = new ProductCategory { Name = row.Category.Trim(), Description = "", IsActive = true, CreatedDate = now, CreatedBy = job.UserId };
                            await uow.Repository<ProductCategory>().AddAsync(category, ct);
                            await uow.SaveChangesAsync(ct);
                            categories[key] = category;
                            newCategories++;
                        }
                        categoryId = category.Id;
                    }

                    var barcode = string.IsNullOrWhiteSpace(row.Barcode) ? null : row.Barcode.Trim();
                    if (barcode is { Length: > 64 }) barcode = null;
                    var markUp = row.Cost > 0 ? Math.Round((row.Price - row.Cost) / row.Cost * 100m, 2) : 0m;

                    if (existing.TryGetValue(row.ExternalId, out var product))
                    {
                        product.ProductCode = row.Sku.Trim();
                        product.Name = row.Name.Trim();
                        product.Barcode = barcode;
                        product.ProductCategoryId = categoryId;
                        product.CurrentCostPrice = row.Cost;
                        product.CurrentSalePrice = row.Price;
                        product.MarkUpPercentage = markUp;
                        product.LowStockCount = row.LowStock;
                        product.IsActive = row.IsActive;
                        product.DetailsVersion++;
                        product.UpdatedDate = now;
                        product.UpdatedBy = job.UserId;
                        await uow.Repository<Product>().UpdateAsync(product, ct);
                        updated++;
                    }
                    else
                    {
                        product = new Product
                        {
                            SyncId = row.ExternalId,
                            ProductCode = row.Sku.Trim(),
                            Name = row.Name.Trim(),
                            Barcode = barcode,
                            Description = row.Description ?? "",
                            ProductCategoryId = categoryId,
                            CurrentCostPrice = row.Cost,
                            CurrentSalePrice = row.Price,
                            MarkUpPercentage = markUp,
                            LowStockCount = row.LowStock,
                            CurrentStock = 0,
                            Note = "", CustomWarning = "", Model = "", ImageFilename = "",
                            IsActive = row.IsActive,
                            CreateDate = now,
                            CreatedBy = job.UserId
                        };
                        await uow.Repository<Product>().AddAsync(product, ct);
                        created++;
                    }
                    if (job.UpdateStock && row.Stock.HasValue) touched.Add((product, row.Stock.Value));
                }
                await uow.SaveChangesAsync(ct);

                // Stock: bring each product to Loyverse's count with an adjustment that says why.
                var adjusted = 0;
                if (touched.Count > 0)
                {
                    AdjustmentReason? inReason = null, outReason = null;
                    foreach (var (product, target) in touched)
                    {
                        var delta = target - product.CurrentStock;
                        if (delta == 0) continue;
                        var inbound = delta > 0;
                        var reason = inbound ? inReason ??= await GetOrCreateReasonAsync(uow, true, ct) : outReason ??= await GetOrCreateReasonAsync(uow, false, ct);
                        await uow.Repository<Adjustment>().AddAsync(new Adjustment
                        {
                            AdjustmentDate = now,
                            ReasonId = reason.Id,
                            Quantity = Math.Abs(delta),
                            CreatedBy = job.UserId,
                            CreatedDate = now,
                            ProductId = product.Id,
                            Note = $"Stock was {product.CurrentStock:0.##}, Loyverse has {target:0.##}.",
                            LocationId = job.LocationId,
                            IsActive = true,
                            Filenames = ""
                        }, ct);
                        product.CurrentStock = target;
                        await uow.Repository<Product>().UpdateAsync(product, ct);
                        adjusted++;
                    }
                    await uow.SaveChangesAsync(ct);
                }

                _tracker.Update(job.TenantId, s =>
                {
                    s.ProductsCreated += created; s.ProductsUpdated += updated; s.CategoriesCreated += newCategories; s.StockAdjusted += adjusted;
                });
            }
        }

        private static async Task<AdjustmentReason> GetOrCreateReasonAsync(IUnitOfWork uow, bool inbound, CancellationToken ct)
        {
            var name = inbound ? StockInReason : StockOutReason;
            var found = (await uow.Repository<AdjustmentReason>().FindAsync(r => r.Name == name, ct)).FirstOrDefault();
            if (found != null) return found;
            var created = new AdjustmentReason
            {
                Name = name,
                Description = inbound ? "Stock loaded from Loyverse when the shop moved over." : "Stock was lower in Loyverse than here.",
                IsActive = true,
                IsInbound = inbound
            };
            await uow.Repository<AdjustmentReason>().AddAsync(created, ct);
            await uow.SaveChangesAsync(ct);
            return created;
        }

        // ------------------------------------------------------------------ sales

        private async Task ImportSalesAsync(LoyverseSyncJob job, LvReceipt[] batch, Dictionary<string, string?> deviceNames, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var syncIds = batch.ToDictionary(r => r.ReceiptNumber, r => StableId("loyverse-receipt:" + r.ReceiptNumber));
                var syncList = syncIds.Values.ToList();
                var already = uow.Query<Invoice>().Where(i => syncList.Contains(i.SyncId)).Select(i => i.SyncId).ToList().ToHashSet();
                var variantIds = batch.SelectMany(r => r.LineItems).Select(l => l.VariantId).Distinct().ToList();
                var products = uow.Query<Product>().Where(p => variantIds.Contains(p.SyncId))
                    .Select(p => new { p.SyncId, p.Id }).ToList().ToDictionary(p => p.SyncId, p => p.Id);

                int created = 0, existed = 0, skipped = 0;
                foreach (var receipt in batch)
                {
                    var syncId = syncIds[receipt.ReceiptNumber];
                    if (already.Contains(syncId)) { existed++; continue; }
                    if (receipt.LineItems.Any(l => !products.ContainsKey(l.VariantId))) { skipped++; continue; }

                    var date = DateTime.SpecifyKind(receipt.ReceiptDate, DateTimeKind.Utc);
                    var payment = receipt.Payments.FirstOrDefault();
                    var paymentName = string.IsNullOrWhiteSpace(payment?.Name) ? "Cash" : payment!.Name!.Trim();
                    var invoice = new Invoice
                    {
                        SyncId = syncId,
                        InvoiceNumber = "LV-" + receipt.ReceiptNumber.Trim(),
                        InvoiceDate = date,
                        InvoiceDueDate = date,
                        StatusId = (int)StatusCollection.InvoiceStatus.Completed,
                        LocationId = job.LocationId,
                        Notes = $"Imported from Loyverse (receipt {receipt.ReceiptNumber}). Paid by {paymentName}." + (string.IsNullOrWhiteSpace(receipt.Note) ? "" : " " + receipt.Note.Trim()),
                        CreatedDate = date,
                        CreatedBy = job.UserId,
                        PaidAmount = receipt.TotalMoney,
                        PaymentMethod = string.Equals(payment?.Type, "CARD", StringComparison.OrdinalIgnoreCase) ? PaymentMethods.Card : PaymentMethods.Cash,
                        SourceChannel = "Loyverse",
                        SourceDeviceId = receipt.PosDeviceId,
                        SourceDeviceName = receipt.PosDeviceId != null ? deviceNames.GetValueOrDefault(receipt.PosDeviceId) : null
                    };
                    foreach (var line in receipt.LineItems)
                    {
                        var gross = Math.Round(line.Price * line.Quantity, 4);
                        invoice.InvoiceItems.Add(new InvoiceItem
                        {
                            SyncId = line.Id is Guid lid && lid != Guid.Empty ? lid : Guid.NewGuid(),
                            // The repository only stamps the tenant on the invoice it is given, not on lines added
                            // through it: without this the lines are hidden by the tenant filter (zero sales).
                            TenantId = job.TenantId,
                            ProductId = products[line.VariantId],
                            Quantity = line.Quantity,
                            SalePrice = line.Price,
                            CostPrice = line.Cost ?? 0,
                            CustomTotalPrice = line.TotalMoney != gross ? line.TotalMoney : null,
                            Remarks = "",
                            StatusId = (int)StatusCollection.InvoiceStatus.Completed
                        });
                    }
                    await uow.Repository<Invoice>().AddAsync(invoice, ct);
                    created++;
                }
                await uow.SaveChangesAsync(ct);
                _tracker.Update(job.TenantId, s => { s.SalesImported += created; s.SalesAlreadyThere += existed; s.SalesSkipped += skipped; });
            }
        }

        // The same receipt number always gives the same SyncId, so a re-run never doubles a sale.
        internal static Guid StableId(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
