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
            var now = DateTime.UtcNow;
            var fresh = new LoyverseSyncStatusDto
            {
                Status = "Running", Stage = "Starting", Detail = "Waiting for the sync worker to pick this up…",
                StartedAt = now, StageStartedAt = now,
                Entries = { new LoyverseLogEntryDto { AtUtc = now, Message = "Sync requested", Kind = "step" } }
            };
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

        public void Log(int tenantId, string message, string kind = "info") => Update(tenantId, s => AddEntry(s, message, kind));

        /// <summary>A new stage: shown as the heading, logged, and its own timer restarted.</summary>
        public void Step(int tenantId, string stage, string? detail = null, int total = 0) => Update(tenantId, s =>
        {
            s.Stage = stage; s.Detail = detail; s.StageStartedAt = DateTime.UtcNow;
            s.Total = total; s.Processed = 0;
            AddEntry(s, stage, "step");
        });

        /// <summary>What is happening within the stage right now. Not logged: it changes too often.</summary>
        public void Detail(int tenantId, string detail) => Update(tenantId, s => s.Detail = detail);

        private static void AddEntry(LoyverseSyncStatusDto s, string message, string kind)
        {
            s.Entries.Add(new LoyverseLogEntryDto { AtUtc = DateTime.UtcNow, Message = message, Kind = kind });
            if (s.Entries.Count > 300) s.Entries.RemoveAt(0);
        }

        public LoyverseSyncStatusDto Get(int tenantId)
        {
            if (!_states.TryGetValue(tenantId, out var s)) return new LoyverseSyncStatusDto();
            lock (s)
            {
                return new LoyverseSyncStatusDto
                {
                    Status = s.Status, Stage = s.Stage, Detail = s.Detail, StageStartedAt = s.StageStartedAt, ProductsCreated = s.ProductsCreated, ProductsUpdated = s.ProductsUpdated,
                    CategoriesCreated = s.CategoriesCreated, StockAdjusted = s.StockAdjusted, SalesImported = s.SalesImported,
                    SalesAlreadyThere = s.SalesAlreadyThere, SalesSkipped = s.SalesSkipped,
                    SalesDeductedStock = s.SalesDeductedStock, UnitsSold = s.UnitsSold, Total = s.Total, Processed = s.Processed,
                    Error = s.Error, Entries = s.Entries.ToList(), StartedAt = s.StartedAt, CompletedAt = s.CompletedAt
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
                    _tracker.Log(job.TenantId, "Sync failed: " + ex.Message, "error");
                    _tracker.Update(job.TenantId, s => { s.Status = "Failed"; s.Error = ex.Message; s.Detail = null; s.CompletedAt = DateTime.UtcNow; });
                }
            }
        }
    }

    /// <summary>
    /// Brings a Loyverse shop into Mercurius: categories, products (items and their variants), stock and
    /// recent sales. Safe to run again: a product is matched by its Loyverse variant id (kept as its
    /// SyncId) and updated; a sale by its receipt number and created once.
    ///
    /// Stock, in this order:
    ///   1. Receipts are read before stock levels, and the moment stock is read is remembered
    ///      (IntegrationSetting.StockSyncedUtc).
    ///   2. An imported sale that Loyverse received after the previous stock read takes its quantity out of
    ///      stock, like a sale rung up here. Older ones are history only: that earlier count already had them.
    ///   3. Whatever difference is left to Loyverse's count is recorded as an adjustment: deliveries, recounts
    ///      and write-offs done in Loyverse. The very first stock sync is labelled "Migration from Loyverse";
    ///      later ones "Loyverse stock sync". So a sale shows up once, as a sale, not again as an adjustment.
    /// </summary>
    public sealed class LoyverseSyncService
    {
        public const string Provider = "Loyverse";
        public const string TokenPurpose = "Mercurius.Integrations.Token";
        public const string StockInReason = "Migration from Loyverse";
        public const string StockOutReason = "Migration from Loyverse (decrease)";
        public const string SyncInReason = "Loyverse stock sync";
        public const string SyncOutReason = "Loyverse stock sync (decrease)";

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

        private async Task<DateTime?> GetStockSyncedUtcAsync(int tenantId, CancellationToken ct)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
            {
                var setting = (await uow.Repository<IntegrationSetting>().FindAsync(s => s.Provider == Provider, ct)).FirstOrDefault();
                return setting?.StockSyncedUtc;
            }
        }

        public async Task RunAsync(LoyverseSyncJob job, CancellationToken ct)
        {
            var t = job.TenantId;
            _tracker.Step(t, "Preparing", "Loading the saved access token…");
            var token = await GetTokenAsync(t, ct) ?? throw new InvalidOperationException("No Loyverse access token is saved.");
            var previousStockRead = await GetStockSyncedUtcAsync(t, ct);
            _tracker.Log(t, previousStockRead is DateTime last
                ? $"Last stock sync was {Ago(last)}. Sales Loyverse received since then will take their units out of stock."
                : "No stock sync yet: this run sets the opening stock, and imported sales are history only.");
            _tracker.Log(t, "Options: " + (job.UpdateStock ? "match stock" : "leave stock alone") + ", " + (job.ImportSales ? "import sales" : "skip sales") + ".");

            _tracker.Step(t, "Connecting to Loyverse", "Checking the access token…");
            var merchant = await _client.GetMerchantAsync(token, ct);
            _tracker.Log(t, $"Connected to {merchant?.BusinessName ?? "Loyverse"}.");

            _tracker.Step(t, "Reading products from Loyverse");
            var categories = await FetchAsync<LvCategory>(t, token, "categories", "categories", true, ct);
            var items = await FetchAsync<LvItem>(t, token, "items", "items", true, ct);
            var devices = await FetchAsync<LvDevice>(t, token, "pos_devices", "POS devices", false, ct);
            _tracker.Log(t, $"Got {N(items.Count, "item")} ({N(items.Sum(i => i.Variants.Count), "variant")}), {N(categories.Count, "category", "categories")}, {N(devices.Count, "POS device")}.");

            // Receipts before stock: a sale made while this runs is then either in the count read below or
            // received after it (and so deducted by the next sync), never neither.
            List<LvReceipt> sales = new();
            if (job.ImportSales)
            {
                _tracker.Step(t, "Reading sales from Loyverse");
                var receipts = await FetchAsync<LvReceipt>(t, token, "receipts", "receipts", false, ct,
                    planLimit => _tracker.Log(t, planLimit, "warn"));
                sales = receipts.Where(r => r.ReceiptType == "SALE" && r.CancelledAt == null && r.LineItems.Count > 0).ToList();
                var left = receipts.Count - sales.Count;
                _tracker.Log(t, $"Got {N(receipts.Count, "receipt")}: {N(sales.Count, "sale")}" + (left > 0 ? $", {left:N0} refunded or cancelled (not imported yet)." : "."));
            }

            _tracker.Step(t, "Reading stock levels from Loyverse");
            var stockReadUtc = DateTime.UtcNow;
            var inventory = await FetchAsync<LvStock>(t, token, "inventory", "stock levels", false, ct);
            _tracker.Log(t, $"Got {N(inventory.Count, "stock level")}.");

            var categoryNames = categories.ToDictionary(c => c.Id, c => c.Name);
            var stock = new Dictionary<Guid, decimal>();
            foreach (var row in inventory) stock[row.VariantId] = stock.GetValueOrDefault(row.VariantId) + (row.InStock ?? 0);
            var products = BuildProducts(items, categoryNames, stock);

            _tracker.Step(t, "Saving products", $"0 of {products.Count:N0}", products.Count);
            foreach (var batch in products.Chunk(250))
            {
                await ImportProductsAsync(job, batch, ct);
                _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"{s.Processed:N0} of {s.Total:N0} · {s.ProductsCreated:N0} new, {s.ProductsUpdated:N0} updated"; });
            }
            var ps = _tracker.Get(t);
            _tracker.Log(t, $"Products saved: {ps.ProductsCreated:N0} new, {ps.ProductsUpdated:N0} updated, {N(ps.CategoriesCreated, "new category", "new categories")}.");

            var salesNote = "";
            if (job.ImportSales)
            {
                // Only products whose stock Loyverse tracks lose stock to a sale; the rest have no count.
                var tracked = products.Where(p => p.Stock.HasValue).Select(p => p.ExternalId).ToHashSet();
                var deviceNames = devices.ToDictionary(d => d.Id, d => d.Name);
                _tracker.Step(t, "Saving sales", $"Checking 0 of {sales.Count:N0}", sales.Count);
                foreach (var batch in sales.Chunk(100))
                {
                    await ImportSalesAsync(job, batch, deviceNames, previousStockRead, tracked, ct);
                    _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"Checked {s.Processed:N0} of {s.Total:N0} · {s.SalesImported:N0} new, {s.SalesAlreadyThere:N0} already here"; });
                }
                var st = _tracker.Get(t);
                salesNote = ", " + N(st.SalesImported, "new sale");
                _tracker.Log(t, $"Sales saved: {st.SalesImported:N0} new, {st.SalesAlreadyThere:N0} already here" + (st.SalesSkipped > 0 ? $", {st.SalesSkipped:N0} skipped (unknown product)." : "."),
                    st.SalesSkipped > 0 ? "warn" : "info");
                if (st.SalesDeductedStock > 0)
                    _tracker.Log(t, $"{N(st.SalesDeductedStock, "new sale")} took {st.UnitsSold:0.##} {(st.UnitsSold == 1 ? "unit" : "units")} out of stock.");
            }

            if (job.UpdateStock)
            {
                var firstStockSync = previousStockRead == null;
                var withStock = products.Where(p => p.Stock.HasValue).ToList();
                _tracker.Step(t, "Matching stock to Loyverse", $"0 of {withStock.Count:N0} tracked products", withStock.Count);
                foreach (var batch in withStock.Chunk(250))
                {
                    await ReconcileStockAsync(job, batch, firstStockSync, ct);
                    _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"{s.Processed:N0} of {s.Total:N0} tracked products · {s.StockAdjusted:N0} adjusted"; });
                }
                _tracker.Log(t, _tracker.Get(t).StockAdjusted == 0
                    ? "Stock matches Loyverse; no adjustments needed."
                    : $"{N(_tracker.Get(t).StockAdjusted, "product")} adjusted to Loyverse's count ({(firstStockSync ? StockInReason : SyncInReason)}).");
            }

            _tracker.Step(t, "Finishing", "Saving the sync result…");
            var summary = N(_tracker.Get(t).ProductsCreated + _tracker.Get(t).ProductsUpdated, "product") + salesNote;
            await SaveResultAsync(t, summary, job.UpdateStock ? stockReadUtc : null, ct);
            _tracker.Log(t, "Finished: " + summary, "done");
            _tracker.Update(t, s => { s.Status = "Completed"; s.Stage = "Done"; s.Detail = null; s.CompletedAt = DateTime.UtcNow; });
        }

        private static string N(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

        private static string Ago(DateTime utc)
        {
            var span = DateTime.UtcNow - DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            if (span.TotalMinutes < 2) return "just now";
            if (span.TotalHours < 2) return $"{span.TotalMinutes:0} minutes ago";
            if (span.TotalDays < 2) return $"{span.TotalHours:0} hours ago";
            return $"{span.TotalDays:0} days ago";
        }

        // One list endpoint, every page, with the page and count shown as it goes and any wait logged.
        private Task<List<T>> FetchAsync<T>(int t, string token, string path, string noun, bool showDeleted, CancellationToken ct,
            Action<string>? onPlanLimit = null) =>
            _client.GetAllAsync<T>(token, path, showDeleted, ct, onPlanLimit,
                onPage: (page, sofar) => _tracker.Detail(t, page == 1 ? $"Downloading {noun}…" : $"Downloading {noun}: page {page} · {sofar:N0} so far"),
                onWait: message => { _tracker.Log(t, message, "wait"); _tracker.Detail(t, message); });

        private async Task SaveResultAsync(int tenantId, string summary, DateTime? stockReadUtc, CancellationToken ct)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
            {
                var setting = (await uow.Repository<IntegrationSetting>().FindAsync(s => s.Provider == Provider, ct)).FirstOrDefault();
                if (setting == null) return;
                setting.LastSyncUtc = DateTime.UtcNow;
                setting.LastSyncSummary = summary;
                if (stockReadUtc != null) setting.StockSyncedUtc = stockReadUtc;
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
                }
                await uow.SaveChangesAsync(ct);

                _tracker.Update(job.TenantId, s =>
                {
                    s.ProductsCreated += created; s.ProductsUpdated += updated; s.CategoriesCreated += newCategories;
                });
            }
        }

        // Brings each product to Loyverse's count, after this run's sales have already taken their share,
        // with an adjustment that says why. What is left is what Loyverse changed outside of sales.
        private async Task ReconcileStockAsync(LoyverseSyncJob job, ProductRow[] batch, bool firstStockSync, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var now = DateTime.UtcNow;
                var ids = batch.Select(p => p.ExternalId).ToList();
                var products = uow.Query<Product>().Where(p => ids.Contains(p.SyncId)).ToList().ToDictionary(p => p.SyncId);
                AdjustmentReason? inReason = null, outReason = null;
                var adjusted = 0;
                foreach (var row in batch)
                {
                    if (!row.Stock.HasValue || !products.TryGetValue(row.ExternalId, out var product)) continue;
                    var target = row.Stock.Value;
                    var delta = target - product.CurrentStock;
                    if (delta == 0) continue;
                    var inbound = delta > 0;
                    var reason = inbound
                        ? inReason ??= await GetOrCreateReasonAsync(uow, true, firstStockSync, ct)
                        : outReason ??= await GetOrCreateReasonAsync(uow, false, firstStockSync, ct);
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
                _tracker.Update(job.TenantId, s => s.StockAdjusted += adjusted);
            }
        }

        private static async Task<AdjustmentReason> GetOrCreateReasonAsync(IUnitOfWork uow, bool inbound, bool firstStockSync, CancellationToken ct)
        {
            var name = firstStockSync ? (inbound ? StockInReason : StockOutReason) : (inbound ? SyncInReason : SyncOutReason);
            var found = (await uow.Repository<AdjustmentReason>().FindAsync(r => r.Name == name, ct)).FirstOrDefault();
            if (found != null) return found;
            var created = new AdjustmentReason
            {
                Name = name,
                Description = firstStockSync
                    ? (inbound ? "Stock loaded from Loyverse when the shop moved over." : "Stock was lower in Loyverse than here.")
                    : (inbound ? "Loyverse had more stock than here (a delivery or recount done in Loyverse)."
                               : "Loyverse had less stock than here, after sales (a write-off or recount done in Loyverse)."),
                IsActive = true,
                IsInbound = inbound
            };
            await uow.Repository<AdjustmentReason>().AddAsync(created, ct);
            await uow.SaveChangesAsync(ct);
            return created;
        }

        // ------------------------------------------------------------------ sales

        // A sale Loyverse received after the previous stock read isn't in the stock copied then, so it takes
        // its quantity out of stock here (tracked products only). Before any stock read, nothing is deducted.
        internal static bool DeductsStock(LvReceipt receipt, DateTime? previousStockRead) =>
            previousStockRead is DateTime cutoff && (receipt.CreatedAt ?? receipt.ReceiptDate) >= cutoff;

        private async Task ImportSalesAsync(LoyverseSyncJob job, LvReceipt[] batch, Dictionary<string, string?> deviceNames,
            DateTime? previousStockRead, HashSet<Guid> trackedVariants, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var syncIds = batch.ToDictionary(r => r.ReceiptNumber, r => StableId("loyverse-receipt:" + r.ReceiptNumber));
                var syncList = syncIds.Values.ToList();
                var already = uow.Query<Invoice>().Where(i => syncList.Contains(i.SyncId)).Select(i => i.SyncId).ToList().ToHashSet();
                var variantIds = batch.SelectMany(r => r.LineItems).Select(l => l.VariantId).Distinct().ToList();
                var products = uow.Query<Product>().Where(p => variantIds.Contains(p.SyncId)).ToList().ToDictionary(p => p.SyncId);

                int created = 0, existed = 0, skipped = 0, deducting = 0;
                decimal units = 0;
                var stockChanged = new HashSet<Product>();
                foreach (var receipt in batch)
                {
                    var syncId = syncIds[receipt.ReceiptNumber];
                    if (already.Contains(syncId)) { existed++; continue; }
                    if (receipt.LineItems.Any(l => !products.ContainsKey(l.VariantId))) { skipped++; continue; }
                    var deduct = DeductsStock(receipt, previousStockRead);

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
                            ProductId = products[line.VariantId].Id,
                            Quantity = line.Quantity,
                            SalePrice = line.Price,
                            CostPrice = line.Cost ?? 0,
                            CustomTotalPrice = line.TotalMoney != gross ? line.TotalMoney : null,
                            Remarks = "",
                            StatusId = (int)StatusCollection.InvoiceStatus.Completed
                        });
                        if (deduct && trackedVariants.Contains(line.VariantId))
                        {
                            var product = products[line.VariantId];
                            product.CurrentStock -= line.Quantity;
                            stockChanged.Add(product);
                            units += line.Quantity;
                        }
                    }
                    await uow.Repository<Invoice>().AddAsync(invoice, ct);
                    created++;
                    if (deduct) deducting++;
                }
                foreach (var product in stockChanged) await uow.Repository<Product>().UpdateAsync(product, ct);
                await uow.SaveChangesAsync(ct);
                _tracker.Update(job.TenantId, s =>
                {
                    s.SalesImported += created; s.SalesAlreadyThere += existed; s.SalesSkipped += skipped;
                    s.SalesDeductedStock += deducting; s.UnitsSold += units;
                });
            }
        }

        // The same receipt number always gives the same SyncId, so a re-run never doubles a sale.
        internal static Guid StableId(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
