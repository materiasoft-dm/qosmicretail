using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Repo.Repositories.Auditing;
using Mercurius.Shared.GCash;
using Mercurius.Shared.Loyverse;
using Mercurius.Shared.Products;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services.Loyverse
{
    public sealed class LoyverseSyncJob
    {
        public int TenantId { get; set; }
        /// <summary>Who started it. Empty when it runs by itself.</summary>
        public Guid UserId { get; set; }
        /// <summary>The branch its sales are for. 0: where the last ones went.</summary>
        public int LocationId { get; set; }
        public bool UpdateStock { get; set; } = true;
        public bool ImportSales { get; set; } = true;
        // The UTC offset of whoever started the sync; times in adjustment notes are written in it.
        public int UtcOffsetMinutes { get; set; }
        /// <summary>Started by <see cref="LoyverseAutoSync"/>, so it asks Loyverse only for what changed since the last sync, and for everything once a day.</summary>
        public bool Automatic { get; set; }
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
                    SalesDeductedStock = s.SalesDeductedStock, UnitsSold = s.UnitsSold,
                    RefundsImported = s.RefundsImported, RefundsAlreadyThere = s.RefundsAlreadyThere, RefundsSkipped = s.RefundsSkipped,
                    UnitsRefunded = s.UnitsRefunded, SalesCancelled = s.SalesCancelled, RefundsCancelled = s.RefundsCancelled,
                    CancelledIgnored = s.CancelledIgnored, UnitsFromCancellations = s.UnitsFromCancellations, Total = s.Total, Processed = s.Processed,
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
                var kind = job.Automatic ? "automatic" : "started by hand";
                try
                {
                    var summary = await _sync.RunAsync(job, stoppingToken);
                    var status = _tracker.Get(job.TenantId);
                    _logger.LogInformation("Loyverse sync ({Kind}) of business {Tenant} finished in {Seconds:0.0} s: {Summary}",
                        kind, job.TenantId, (status.CompletedAt - status.StartedAt)?.TotalSeconds, summary);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Mercurius is stopping, so the Loyverse sync ({Kind}) of business {Tenant} was cut short. The next one picks up from there", kind, job.TenantId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Loyverse sync ({Kind}) of business {Tenant} failed", kind, job.TenantId);
                    _tracker.Log(job.TenantId, "Sync failed: " + ex.Message, "error");
                    _tracker.Update(job.TenantId, s => { s.Status = "Failed"; s.Error = ex.Message; s.Detail = null; s.CompletedAt = DateTime.UtcNow; });
                    await _sync.SaveErrorAsync(job.TenantId, ex.Message);
                }
            }
        }
    }

    /// <summary>
    /// Brings a Loyverse shop into Mercurius: categories, products (items and their variants), stock and
    /// recent sales. Safe to run again: a product is matched by its Loyverse variant id (kept as its
    /// SyncId) and updated when something differs; a sale by its receipt number and created once.
    ///
    /// A sync that runs by itself (<see cref="LoyverseSyncJob.Automatic"/>) asks only for the items, receipts and stock levels that
    /// changed since the last one: a few seconds and three or four requests, where reading everything takes a minute. Once a day, and
    /// when a new item turns up, it reads everything after all.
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
        private const string SalesChannel = "Loyverse";

        /// <summary>This business copies its items, prices and stock from Loyverse, so a later sync replaces what was changed here.</summary>
        public static bool IsConnected(IUnitOfWork unitOfWork) =>
            unitOfWork.Query<IntegrationSetting>().Any(s => s.Provider == Provider && s.ProtectedToken != null && s.ProtectedToken != "");

        public const string TokenPurpose = "Mercurius.Integrations.Token";
        public const string StockInReason = "Migration from Loyverse";
        public const string StockOutReason = "Migration from Loyverse (decrease)";
        public const string SyncInReason = "Loyverse stock sync";
        public const string SyncOutReason = "Loyverse stock sync (decrease)";

        // In case Loyverse didn't report a change, e.g. a renamed category.
        private static readonly TimeSpan CompareEverythingEvery = TimeSpan.FromHours(24);
        // Clocks differ a little, and what Loyverse received while the last sync was reading may have been missed by it.
        private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(10);

        private readonly LoyverseClient _client;
        private readonly IServiceScopeFactory _scopes;
        private readonly LoyverseSyncTracker _tracker;
        private readonly LoyverseSyncQueue _queue;
        private readonly IDataProtectionProvider _protection;
        private readonly ILogger<LoyverseSyncService> _logger;

        public LoyverseSyncService(LoyverseClient client, IServiceScopeFactory scopes, LoyverseSyncTracker tracker, LoyverseSyncQueue queue,
            IDataProtectionProvider protection, ILogger<LoyverseSyncService> logger)
        {
            _client = client; _scopes = scopes; _tracker = tracker; _queue = queue; _protection = protection; _logger = logger;
        }

        public enum StartResult { Started, NoToken, AlreadyRunning }

        /// <summary>Hands a sync to the background worker.</summary>
        public async Task<StartResult> StartAsync(LoyverseSyncJob job, CancellationToken ct)
        {
            if (await GetTokenAsync(job.TenantId, ct) == null) return StartResult.NoToken;
            if (!_tracker.TryStart(job.TenantId)) return StartResult.AlreadyRunning;
            await _queue.EnqueueAsync(job, ct);
            return StartResult.Started;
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

        // Everything a sync writes goes to the business that started it (every query and insert runs
        // as that tenant, Open) and to one of that business's own branches: the starter's current
        // branch if it is one (by itself: the branch of the last imported sale), else the business's first branch.
        private int ResolveBranch(int tenantId, int requested)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
            {
                var branches = uow.Query<Location>();
                if (requested == 0)
                    requested = uow.Query<Invoice>().Where(i => i.SourceChannel == SalesChannel).OrderByDescending(i => i.Id).Select(i => i.LocationId).FirstOrDefault();
                if (requested > 0 && branches.Any(l => l.Id == requested)) return requested;
                var first = branches.OrderByDescending(l => l.IsActive).ThenBy(l => l.Id).Select(l => l.Id).FirstOrDefault();
                return first > 0 ? first : throw new InvalidOperationException("This business has no branch to import into. Add one under Settings → Locations.");
            }
        }

        private async Task<IntegrationSetting?> GetSettingAsync(int tenantId, CancellationToken ct)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
                return (await uow.Repository<IntegrationSetting>().FindAsync(s => s.Provider == Provider, ct)).FirstOrDefault();
        }

        public async Task<string?> GetTokenAsync(int tenantId, CancellationToken ct) => Unprotect((await GetSettingAsync(tenantId, ct))?.ProtectedToken);

        /// <returns>What it brought over, in a few words.</returns>
        public async Task<string> RunAsync(LoyverseSyncJob job, CancellationToken ct)
        {
            var t = job.TenantId;
            if (t <= 0) throw new InvalidOperationException("The sync has no business to import into.");
            var startedUtc = DateTime.UtcNow;
            _tracker.Step(t, "Preparing", "Loading the saved access token…");
            job.LocationId = ResolveBranch(t, job.LocationId);
            var setting = await GetSettingAsync(t, ct);
            var token = Unprotect(setting?.ProtectedToken) ?? throw new InvalidOperationException("No Loyverse access token is saved.");
            await UpdateSettingAsync(t, s => s.LastAttemptUtc = startedUtc, ct);
            var previousStockRead = setting!.StockSyncedUtc;
            _tracker.Log(t, previousStockRead is DateTime last
                ? $"Last stock sync was {Ago(last)}. Sales Loyverse received since then will take their units out of stock."
                : "No stock sync yet: this run sets the opening stock, and imported sales are history only.");
            _tracker.Log(t, "Options: " + (job.UpdateStock ? "match stock" : "leave stock alone") + ", " + (job.ImportSales ? "import sales" : "skip sales") + ".");

            // Null: read everything.
            var since = job.Automatic && setting.SyncedUntilUtc is DateTime until && setting.LastFullSyncUtc > startedUtc - CompareEverythingEvery ? until - Overlap : (DateTime?)null;
            if (since != null)
            {
                _tracker.Log(t, "This sync runs by itself, so it asks Loyverse only for what changed since the last one.");
            }
            else
            {
                _tracker.Step(t, "Connecting to Loyverse", "Checking the access token…");
                var merchant = await _client.GetMerchantAsync(token, ct);
                _tracker.Log(t, $"Connected to {merchant?.BusinessName ?? "Loyverse"}.");
            }

            _tracker.Step(t, "Reading products from Loyverse");
            var items = await FetchAsync<LvItem>(t, token, "items", "items", true, ct, since: since);
            if (since != null && HasNewItem(t, items))
            {
                // Whether it is one that was added here first can only be told among all of Loyverse's items.
                _tracker.Log(t, "Loyverse has a new item, so this sync compares everything.");
                since = null;
                items = await FetchAsync<LvItem>(t, token, "items", "items", true, ct);
            }
            var categories = since == null || items.Count > 0 ? await FetchAsync<LvCategory>(t, token, "categories", "categories", true, ct) : new();
            _tracker.Log(t, $"Got {N(items.Count, "item")} ({N(items.Sum(i => i.Variants.Count), "variant")}), {N(categories.Count, "category", "categories")}.");

            // Receipts before stock: a sale made while this runs is then either in the count read below or
            // received after it (and so deducted by the next sync), never neither.
            List<LvReceipt> sales = new(), refunds = new(), cancelledSales = new(), cancelledRefunds = new();
            List<LvDevice> devices = new();
            if (job.ImportSales)
            {
                _tracker.Step(t, "Reading sales from Loyverse");
                var receipts = await FetchAsync<LvReceipt>(t, token, "receipts", "receipts", false, ct,
                    planLimit => _tracker.Log(t, planLimit, "warn"), since);
                if (receipts.Count > 0) devices = await FetchAsync<LvDevice>(t, token, "pos_devices", "POS devices", false, ct);
                (sales, refunds, cancelledSales, cancelledRefunds) = SplitReceipts(receipts);
                var parts = new List<string> { N(sales.Count, "sale") };
                if (refunds.Count > 0) parts.Add(N(refunds.Count, "refund"));
                if (cancelledSales.Count + cancelledRefunds.Count > 0)
                    parts.Add(N(cancelledSales.Count + cancelledRefunds.Count, "cancelled receipt"));
                _tracker.Log(t, $"Got {N(receipts.Count, "receipt")}: {string.Join(", ", parts)}.");
            }

            _tracker.Step(t, "Reading stock levels from Loyverse");
            var stockReadUtc = DateTime.UtcNow;
            var inventory = await FetchAsync<LvStock>(t, token, "inventory", "stock levels", false, ct, since: since);
            if (since != null) inventory = await WithEveryStoreAsync(t, token, inventory, ct);
            _tracker.Log(t, $"Got {N(inventory.Count, "stock level")}.");

            var categoryNames = categories.ToDictionary(c => c.Id, c => c.Name);
            var stock = new Dictionary<Guid, decimal>();
            foreach (var row in inventory)
                if (row.InStock is decimal count) stock[row.VariantId] = stock.GetValueOrDefault(row.VariantId) + count;
            var products = BuildProducts(items, categoryNames, since == null ? stock : null);
            // Loyverse's counts to match here. Items whose stock it doesn't track have none, and no stock level that changes.
            var counts = since == null
                ? products.Where(p => p.Stock.HasValue).ToDictionary(p => p.ExternalId, p => p.Stock!.Value)
                : stock;
            var stockHistory = StockChanges(items, inventory);

            _tracker.Step(t, "Saving products", $"0 of {products.Count:N0}", products.Count);
            var addedHere = since == null ? ItemsNotInLoyverse(job.TenantId, products) : new();
            var linked = new List<string>();
            foreach (var batch in products.Chunk(250))
            {
                await ImportProductsAsync(job, batch, addedHere, linked, ct);
                _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"{s.Processed:N0} of {s.Total:N0} · {s.ProductsCreated:N0} new, {s.ProductsUpdated:N0} updated"; });
            }
            var ps = _tracker.Get(t);
            _tracker.Log(t, $"Products saved: {ps.ProductsCreated:N0} new, {ps.ProductsUpdated:N0} updated, {N(ps.CategoriesCreated, "new category", "new categories")}.");
            if (linked.Count > 0)
                _tracker.Log(t, $"{N(linked.Count, "item")} added here before Loyverse had {(linked.Count == 1 ? "it" : "them")}, now linked instead of added twice: {Names(linked)}.");
            var temporary = addedHere.Where(p => TemporarySku.Is(p.Sku)).Select(p => p.Name).ToList();
            if (ps.ProductsCreated > 0 && temporary.Count > 0)
                _tracker.Log(t, $"{N(temporary.Count, "item")} added here still {(temporary.Count == 1 ? "has" : "have")} a temporary SKU and no match in Loyverse: {Names(temporary)}. "
                    + "If one of the new Loyverse items is the same thing under another name, deactivate the temporary one under Products.", "warn");

            if (job.ImportSales)
            {
                // Only products whose stock Loyverse tracks lose stock to a sale; the rest have no count.
                var tracked = counts.Keys.ToHashSet();
                var deviceNames = devices.ToDictionary(d => d.Id, d => d.Name);
                _tracker.Step(t, "Saving sales", $"Checking 0 of {sales.Count:N0}", sales.Count);
                foreach (var batch in sales.Chunk(100))
                {
                    await ImportSalesAsync(job, batch, deviceNames, previousStockRead, tracked, ct);
                    _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"Checked {s.Processed:N0} of {s.Total:N0} · {s.SalesImported:N0} new, {s.SalesAlreadyThere:N0} already here"; });
                }
                var st = _tracker.Get(t);
                _tracker.Log(t, $"Sales saved: {st.SalesImported:N0} new, {st.SalesAlreadyThere:N0} already here" + (st.SalesSkipped > 0 ? $", {st.SalesSkipped:N0} skipped (unknown product)." : "."),
                    st.SalesSkipped > 0 ? "warn" : "info");
                if (st.SalesDeductedStock > 0)
                    _tracker.Log(t, $"{N(st.SalesDeductedStock, "new sale")} took {Units(st.UnitsSold)} out of stock.");

                // Refunds after sales, so a refund of a sale first seen in this run finds it.
                if (refunds.Count > 0)
                {
                    _tracker.Step(t, "Saving refunds", $"Checking 0 of {refunds.Count:N0}", refunds.Count);
                    foreach (var batch in refunds.Chunk(100))
                    {
                        await ImportRefundsAsync(job, batch, previousStockRead, tracked, ct);
                        _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"Checked {s.Processed:N0} of {s.Total:N0} · {s.RefundsImported:N0} new, {s.RefundsAlreadyThere:N0} already here"; });
                    }
                    var rs = _tracker.Get(t);
                    _tracker.Log(t, $"Refunds saved: {rs.RefundsImported:N0} new, {rs.RefundsAlreadyThere:N0} already here"
                        + (rs.RefundsSkipped > 0 ? $", {rs.RefundsSkipped:N0} skipped (the sale they refund isn't here: older than the sales Loyverse returned, or skipped)." : "."),
                        rs.RefundsSkipped > 0 ? "warn" : "info");
                    if (rs.UnitsRefunded > 0)
                        _tracker.Log(t, $"New refunds put {Units(rs.UnitsRefunded)} back into stock.");
                }

                // A refund is cancelled before its sale can be (Loyverse's rule), so undo refunds first.
                if (cancelledSales.Count + cancelledRefunds.Count > 0)
                {
                    var total = cancelledSales.Count + cancelledRefunds.Count;
                    _tracker.Step(t, "Applying cancelled receipts", $"Checking 0 of {total:N0}", total);
                    foreach (var batch in cancelledRefunds.Chunk(100))
                    {
                        await ReverseCancelledRefundsAsync(job, batch, previousStockRead, tracked, ct);
                        _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"Checked {s.Processed:N0} of {s.Total:N0}"; });
                    }
                    foreach (var batch in cancelledSales.Chunk(100))
                    {
                        await ReverseCancelledSalesAsync(job, batch, previousStockRead, tracked, ct);
                        _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"Checked {s.Processed:N0} of {s.Total:N0}"; });
                    }
                    var cs = _tracker.Get(t);
                    _tracker.Log(t, $"Cancelled in Loyverse: {N(cs.SalesCancelled, "imported sale")} and {N(cs.RefundsCancelled, "imported refund")} reversed here"
                        + (cs.CancelledIgnored > 0 ? $"; {cs.CancelledIgnored:N0} never imported or already reversed (nothing to do)." : "."));
                    if (cs.UnitsFromCancellations != 0)
                        _tracker.Log(t, cs.UnitsFromCancellations > 0
                            ? $"Cancellations put {Units(cs.UnitsFromCancellations)} back into stock."
                            : $"Cancellations took {Units(-cs.UnitsFromCancellations)} out of stock.");
                }
            }

            if (job.UpdateStock)
            {
                var firstStockSync = previousStockRead == null;
                _tracker.Step(t, "Matching stock to Loyverse", $"0 of {counts.Count:N0} tracked products", counts.Count);
                foreach (var batch in counts.Chunk(250))
                {
                    await ReconcileStockAsync(job, batch, firstStockSync, stockHistory, ct);
                    _tracker.Update(t, s => { s.Processed += batch.Length; s.Detail = $"{s.Processed:N0} of {s.Total:N0} tracked products · {s.StockAdjusted:N0} adjusted"; });
                }
                foreach (var batch in SoldOut(items, counts, stockHistory).Chunk(250)) await SaveSoldOutAsync(t, batch, ct);
                _tracker.Log(t, _tracker.Get(t).StockAdjusted == 0
                    ? "Stock matches Loyverse; no adjustments needed."
                    : $"{N(_tracker.Get(t).StockAdjusted, "product")} adjusted to Loyverse's count ({(firstStockSync ? StockInReason : SyncInReason)}).");
            }

            _tracker.Step(t, "Finishing", "Saving the sync result…");
            var summary = Summary(_tracker.Get(t));
            await UpdateSettingAsync(t, s =>
            {
                s.LastSyncUtc = DateTime.UtcNow;
                s.LastSyncSummary = summary;
                s.LastError = null;
                if (job.UpdateStock) s.StockSyncedUtc = stockReadUtc;
                if (!job.UpdateStock || !job.ImportSales) return; // part of it was left out, so the next automatic one still has to ask for that
                s.SyncedUntilUtc = startedUtc;
                if (since == null) s.LastFullSyncUtc = startedUtc;
            }, ct);
            _tracker.Log(t, "Finished: " + summary, "done");
            _tracker.Update(t, s => { s.Status = "Completed"; s.Stage = "Done"; s.Detail = null; s.CompletedAt = DateTime.UtcNow; });
            return summary;
        }

        internal static string Summary(LoyverseSyncStatusDto s)
        {
            var parts = new (int Count, string Text)[]
            {
                (s.SalesImported, N(s.SalesImported, "new sale")),
                (s.RefundsImported, N(s.RefundsImported, "new refund")),
                (s.SalesCancelled + s.RefundsCancelled, N(s.SalesCancelled + s.RefundsCancelled, "cancellation")),
                (s.ProductsCreated, N(s.ProductsCreated, "new product")),
                (s.ProductsUpdated, N(s.ProductsUpdated, "product") + " updated"),
                (s.StockAdjusted, N(s.StockAdjusted, "stock count") + " corrected")
            };
            return string.Join(", ", parts.Where(p => p.Count > 0).Select(p => p.Text)) is { Length: > 0 } text ? text : "nothing new";
        }

        private static string Units(decimal n) => $"{n:0.##} {(n == 1 ? "unit" : "units")}";

        /// <summary>Receipts by what the sync does with them: sales and refunds to import, cancelled ones to undo.</summary>
        internal static (List<LvReceipt> Sales, List<LvReceipt> Refunds, List<LvReceipt> CancelledSales, List<LvReceipt> CancelledRefunds)
            SplitReceipts(List<LvReceipt> receipts)
        {
            static bool Is(LvReceipt r, string type) => string.Equals(r.ReceiptType, type, StringComparison.OrdinalIgnoreCase);
            return (
                receipts.Where(r => Is(r, "SALE") && r.CancelledAt == null && r.LineItems.Count > 0).ToList(),
                // Oldest first, so two refunds of the same line are matched in the order they happened.
                receipts.Where(r => Is(r, "REFUND") && r.CancelledAt == null && !string.IsNullOrWhiteSpace(r.RefundFor) && r.LineItems.Count > 0)
                    .OrderBy(r => r.CreatedAt ?? r.ReceiptDate).ToList(),
                receipts.Where(r => Is(r, "SALE") && r.CancelledAt != null).ToList(),
                receipts.Where(r => Is(r, "REFUND") && r.CancelledAt != null).ToList());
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
            Action<string>? onPlanLimit = null, DateTime? since = null, string? filter = null) =>
            _client.GetAllAsync<T>(token, path, showDeleted, ct, onPlanLimit,
                onPage: (page, sofar) => _tracker.Detail(t, page == 1 ? $"Fetching {noun} from Loyverse…" : $"Fetching {noun}: page {page} · {sofar:N0} so far"),
                onWait: message => { _tracker.Log(t, message, "wait"); _tracker.Detail(t, message); },
                filter: since is DateTime from ? LoyverseClient.ChangedSince(from) : filter);

        // Loyverse counts per store, and the stock here is that of all its stores together: for an item that changed in one, read them all.
        private async Task<List<LvStock>> WithEveryStoreAsync(int t, string token, List<LvStock> changed, CancellationToken ct)
        {
            var variants = changed.Select(r => r.VariantId).Distinct().Chunk(LoyverseClient.MaxVariants).ToList();
            if (variants.Count > 10) return await FetchAsync<LvStock>(t, token, "inventory", "stock levels", false, ct); // fewer requests than asking for each
            var all = new List<LvStock>();
            foreach (var some in variants)
                all.AddRange(await FetchAsync<LvStock>(t, token, "inventory", "stock levels", false, ct, filter: LoyverseClient.OfVariants(some)));
            return all;
        }

        private bool HasNewItem(int tenantId, List<LvItem> items)
        {
            var ids = items.Where(i => i.DeletedAt == null).SelectMany(i => i.Variants).Where(v => v.DeletedAt == null).Select(v => v.VariantId).Distinct().ToList();
            if (ids.Count == 0) return false;
            var (scope, uow) = Open(tenantId);
            using (scope) return uow.Query<Product>().Count(p => ids.Contains(p.SyncId)) < ids.Count;
        }

        // How a sync went isn't a change someone made to the settings: the audit trail would get a row for every sync.
        private async Task UpdateSettingAsync(int tenantId, Action<IntegrationSetting> change, CancellationToken ct)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
            using (AuditSuppression.Begin())
            {
                var setting = (await uow.Repository<IntegrationSetting>().FindAsync(s => s.Provider == Provider, ct)).FirstOrDefault();
                if (setting == null) return;
                change(setting);
                await uow.Repository<IntegrationSetting>().UpdateAsync(setting, ct);
                await uow.SaveChangesAsync(ct);
            }
        }

        /// <summary>For the sync page and the bell, which outlive the progress in memory.</summary>
        public async Task SaveErrorAsync(int tenantId, string error)
        {
            try
            {
                await UpdateSettingAsync(tenantId, s => s.LastError = error.Length <= 500 ? error : error[..500], CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Couldn't save why the Loyverse sync of business {Tenant} failed", tenantId);
            }
        }

        // ------------------------------------------------------------------ mapping

        internal sealed record ProductRow(Guid ExternalId, string Sku, string Name, string? Barcode, string? Category,
            decimal Cost, decimal Price, decimal? Stock, decimal LowStock, bool IsActive, string? Description);

        /// <param name="stock">Every stock level, or null when only the changed ones were read.</param>
        internal static List<ProductRow> BuildProducts(List<LvItem> items, Dictionary<string, string> categoryNames, Dictionary<Guid, decimal>? stock)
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
                        item.TrackStock ? stock?.GetValueOrDefault(v.VariantId) : null,
                        store?.LowStock ?? 0,
                        item.DeletedAt == null && v.DeletedAt == null,
                        item.Description));
                }
            }
            return rows;
        }

        // ------------------------------------------------------------------ products

        internal sealed record LocalItem(int Id, string Name, string Sku, string? Barcode);

        // Active products that didn't come from Loyverse, e.g. ones added while ordering from a supplier.
        private List<LocalItem> ItemsNotInLoyverse(int tenantId, List<ProductRow> products)
        {
            var known = products.Select(p => p.ExternalId).ToHashSet();
            var (scope, uow) = Open(tenantId);
            using (scope)
            {
                return uow.Query<Product>().Where(p => p.IsActive)
                    .Select(p => new { p.Id, p.SyncId, p.Name, p.ProductCode, p.Barcode }).ToList()
                    .Where(p => !known.Contains(p.SyncId))
                    .Select(p => new LocalItem(p.Id, p.Name ?? "", p.ProductCode ?? "", p.Barcode)).ToList();
            }
        }

        // The item added here that a new Loyverse item is: the same barcode, or the same name when the SKU is temporary or
        // the same too (names alone can repeat). Null when there is none, or more than one could be meant.
        internal static LocalItem? FindAddedHere(ProductRow row, List<LocalItem> addedHere)
        {
            static string Plain(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

            if (!row.IsActive) return null;
            var matches = string.IsNullOrWhiteSpace(row.Barcode) ? new() : addedHere.Where(p => p.Barcode == row.Barcode.Trim()).ToList();
            if (matches.Count == 0)
            {
                var name = Plain(row.Name);
                matches = addedHere.Where(p => Plain(p.Name) == name
                    && (TemporarySku.Is(p.Sku) || string.Equals(p.Sku.Trim(), row.Sku.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        private static string Names(List<string> names) =>
            string.Join(", ", names.Take(10)) + (names.Count > 10 ? $" and {names.Count - 10:N0} more" : "");

        private async Task ImportProductsAsync(LoyverseSyncJob job, ProductRow[] batch, List<LocalItem> addedHere, List<string> linked, CancellationToken ct)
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

                    // From here on it is the Loyverse item: orders and deliveries that name it stay as they are.
                    var isLinkedNow = false;
                    if (!existing.ContainsKey(row.ExternalId) && FindAddedHere(row, addedHere) is { } local
                        && await uow.Repository<Product>().GetByIdAsync(local.Id, ct) is { } adopted)
                    {
                        adopted.SyncId = row.ExternalId;
                        existing[row.ExternalId] = adopted;
                        addedHere.Remove(local);
                        linked.Add(row.Name.Trim());
                        isLinkedNow = true;
                    }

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
                        var before = FromLoyverse(product);
                        var oldName = product.Name;
                        product.ProductCode = row.Sku.Trim();
                        product.Name = row.Name.Trim();
                        // One saved here by scanning it stays while Loyverse has none for the item.
                        product.Barcode = barcode ?? product.Barcode;
                        product.ProductCategoryId = categoryId;
                        product.CurrentCostPrice = row.Cost;
                        product.CurrentSalePrice = row.Price;
                        product.MarkUpPercentage = markUp;
                        product.LowStockCount = row.LowStock;
                        product.IsActive = row.IsActive;
                        product.GCashKind ??= GCashItems.FromName(row.Name);
                        GenericNameFields.FollowName(product, oldName, row.Category);
                        // Most items are the same every time. Saving them anyway wrote a row for each to the audit trail, with every sync.
                        if (!isLinkedNow && FromLoyverse(product) == before) continue;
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
                            GCashKind = GCashItems.FromName(row.Name),
                            CreateDate = now,
                            CreatedBy = job.UserId
                        };
                        GenericNameFields.FollowName(product, null, row.Category);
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

        private static (string?, string?, string?, string?, string?, int?, decimal?, decimal?, decimal, decimal, bool, int?) FromLoyverse(Product p) =>
            (p.ProductCode, p.Name, p.GenericName, p.BrandName, p.Barcode, p.ProductCategoryId, p.CurrentCostPrice, p.CurrentSalePrice, p.MarkUpPercentage, p.LowStockCount, p.IsActive, p.GCashKind);

        // Brings each product to Loyverse's count, after this run's sales have already taken their share,
        // with an adjustment that says why. What is left is what Loyverse changed outside of sales.
        private async Task ReconcileStockAsync(LoyverseSyncJob job, KeyValuePair<Guid, decimal>[] batch, bool firstStockSync,
            Dictionary<Guid, StockChange> history, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var now = DateTime.UtcNow;
                var syncedBy = job.Automatic ? "itself" : await SyncedByAsync(uow, job.UserId, ct);
                var ids = batch.Select(p => p.Key).ToList();
                var products = uow.Query<Product>().Where(p => ids.Contains(p.SyncId)).ToList().ToDictionary(p => p.SyncId);
                AdjustmentReason? inReason = null, outReason = null;
                var adjusted = 0;
                foreach (var (variant, target) in batch)
                {
                    if (!products.TryGetValue(variant, out var product)) continue;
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
                        Note = StockNote(product.CurrentStock, target, firstStockSync, job.ImportSales,
                            history.GetValueOrDefault(variant), syncedBy, now, job.UtcOffsetMinutes),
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

        // When Loyverse's count last changed for a variant (latest across stores) and when its item was last saved.
        internal sealed record StockChange(DateTime? StockChangedUtc, DateTime? ItemEditedUtc);

        internal static Dictionary<Guid, StockChange> StockChanges(List<LvItem> items, List<LvStock> inventory)
        {
            var changed = new Dictionary<Guid, DateTime>();
            foreach (var row in inventory)
                if (row.UpdatedAt is DateTime at && (!changed.TryGetValue(row.VariantId, out var seen) || at > seen))
                    changed[row.VariantId] = at;
            // An item that isn't among them hasn't been edited since the last sync.
            var result = changed.ToDictionary(c => c.Key, c => new StockChange(c.Value, null));
            foreach (var item in items)
                foreach (var v in item.Variants)
                    result[v.VariantId] = new StockChange(changed.TryGetValue(v.VariantId, out var at) ? at : null, item.UpdatedAt);
            return result;
        }

        // Loyverse saves the item and its count within a moment of each other when "In stock" is edited on the item.
        private static readonly TimeSpan SameEdit = TimeSpan.FromMinutes(2);

        /// <summary>Since when there is none of the items Loyverse has none of. An item that never had any isn't among them: its stock only "changed" when it was added.</summary>
        internal static Dictionary<Guid, DateTime> SoldOut(List<LvItem> items, Dictionary<Guid, decimal> counts, Dictionary<Guid, StockChange> history)
        {
            var added = items.SelectMany(i => i.Variants).Where(v => v.CreatedAt != null).ToDictionary(v => v.VariantId, v => v.CreatedAt!.Value);
            var result = new Dictionary<Guid, DateTime>();
            foreach (var (variant, count) in counts)
                if (count <= 0 && history.GetValueOrDefault(variant)?.StockChangedUtc is DateTime at && !(added.TryGetValue(variant, out var created) && (at - created).Duration() <= SameEdit))
                    result[variant] = at;
            return result;
        }

        // Not in the audit trail: the sale or adjustment that emptied the shelf is there already.
        private async Task SaveSoldOutAsync(int tenantId, KeyValuePair<Guid, DateTime>[] batch, CancellationToken ct)
        {
            var (scope, uow) = Open(tenantId);
            using (scope)
            using (AuditSuppression.Begin())
            {
                var since = batch.ToDictionary(b => b.Key, b => b.Value);
                var ids = since.Keys.ToList();
                foreach (var product in uow.Query<Product>().Where(p => ids.Contains(p.SyncId)).ToList().Where(p => p.SoldOutUtc != since[p.SyncId]))
                {
                    product.SoldOutUtc = since[product.SyncId];
                    await uow.Repository<Product>().UpdateAsync(product, ct);
                }
                await uow.SaveChangesAsync(ct);
            }
        }

        // The adjustment's note: the counts, when and how Loyverse's count changed (as far as its API tells),
        // and who ran the sync here. Loyverse's API has no stock history and doesn't say who changed a count.
        internal static string StockNote(decimal was, decimal target, bool firstStockSync, bool salesImported,
            StockChange? change, string? syncedBy, DateTime syncedUtc, int utcOffsetMinutes)
        {
            var parts = new List<string> { $"Stock was {was:0.##}, Loyverse has {target:0.##}." };
            if (!firstStockSync && change?.StockChangedUtc is DateTime changedUtc)
            {
                var how = change.ItemEditedUtc is DateTime edited && (edited - changedUtc).Duration() <= SameEdit
                    ? "the item was edited at the same time, so its stock count was most likely changed on the item screen"
                    : "the item itself wasn't edited, so it was most likely an inventory change in Loyverse (stock count, received stock, or a stock adjustment)";
                parts.Add($"Loyverse's count changed {Stamp(changedUtc, utcOffsetMinutes)}"
                    + (salesImported ? ", not by a sale or refund: " : ": ") + how + ".");
            }
            parts.Add($"Synced{(string.IsNullOrWhiteSpace(syncedBy) ? "" : " by " + syncedBy)} {Stamp(syncedUtc, utcOffsetMinutes)}.");
            return string.Join(" ", parts);
        }

        private const string StampFormat = "d MMM yyyy h:mm tt";

        private static string Stamp(DateTime utc, int utcOffsetMinutes) =>
            DateTime.SpecifyKind(utc, DateTimeKind.Utc).AddMinutes(utcOffsetMinutes)
                .ToString(StampFormat, System.Globalization.CultureInfo.InvariantCulture);

        private static readonly System.Text.RegularExpressions.Regex CountChanged = new(@"Loyverse's count changed (\d{1,2} \w{3} \d{4} \d{1,2}:\d{2} [AP]M)");

        // When Loyverse's count changed, in the shop's time: read back from StockNote. Null when the note doesn't say.
        internal static DateTime? CountChangedAt(string? note) =>
            CountChanged.Match(note ?? "") is { Success: true } found
            && DateTime.TryParseExact(found.Groups[1].Value, StampFormat, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at : null;

        private static async Task<string?> SyncedByAsync(IUnitOfWork uow, Guid userId, CancellationToken ct)
        {
            var id = userId.ToString();
            var user = await uow.Query<MercuriusUser>().Where(u => u.Id == id)
                .Select(u => new { u.FirstName, u.LastName, u.Email }).FirstOrDefaultAsync(ct);
            if (user == null) return null;
            var name = $"{user.FirstName} {user.LastName}".Trim();
            return name.Length > 0 ? name : user.Email;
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

        // GCash is one of the shop's own payment types in Loyverse (type OTHER), so it is told by its name.
        private static bool IsGCash(LvPayment p) =>
            p.Name != null && p.Name.Replace(" ", "").Replace("-", "").Contains("gcash", StringComparison.OrdinalIgnoreCase);

        internal static decimal GCashPaid(LvReceipt receipt) => receipt.Payments.Where(IsGCash).Sum(p => p.MoneyAmount);

        private static string MethodOf(LvReceipt receipt)
        {
            var payment = receipt.Payments.FirstOrDefault();
            if (payment != null && IsGCash(payment)) return PaymentMethods.GCash;
            return string.Equals(payment?.Type, "CARD", StringComparison.OrdinalIgnoreCase) ? PaymentMethods.Card : PaymentMethods.Cash;
        }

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

                // Sales imported before GCash was tracked were all stored as cash: put that right from the receipt.
                var paidByGCash = batch.Where(r => GCashPaid(r) > 0).ToDictionary(r => syncIds[r.ReceiptNumber]);
                var gcashIds = paidByGCash.Keys.Where(already.Contains).ToList();
                foreach (var old in uow.Query<Invoice>().Where(i => gcashIds.Contains(i.SyncId) && i.GCashAmount == null).ToList())
                {
                    old.GCashAmount = GCashPaid(paidByGCash[old.SyncId]);
                    old.PaymentMethod = MethodOf(paidByGCash[old.SyncId]);
                    await uow.Repository<Invoice>().UpdateAsync(old, ct);
                }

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
                        PaymentMethod = MethodOf(receipt),
                        GCashAmount = GCashPaid(receipt) is > 0 and var gcash ? gcash : null,
                        SourceChannel = SalesChannel,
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

        // ------------------------------------------------------------------ refunds and cancellations
        //
        // Stock follows the same rule as sales: something Loyverse did after the previous stock read isn't in
        // the count copied then, so it moves stock here (tracked products only); anything older is already in
        // that count and is history only. "Did" means when the refund was received, or when the cancel happened.
        // The adjustment that matches stock afterwards then only sees what none of these explain.

        public const string RefundReasonName = "Refunded in Loyverse";
        public const string RefundStockReason = "Refund";
        public const string SaleCancelledReason = "Loyverse sale cancelled";
        public const string RefundCancelledReason = "Loyverse refund cancelled";

        internal static bool MovesStock(DateTime? happenedUtc, DateTime? previousStockRead) =>
            previousStockRead is DateTime cutoff && happenedUtc is DateTime at && at >= cutoff;

        internal static string RefundNumber(LvReceipt receipt) => "LV-" + receipt.ReceiptNumber.Trim();

        private static Guid SaleSyncId(string receiptNumber) => StableId("loyverse-receipt:" + receiptNumber.Trim());

        private static decimal Refunded(Dictionary<int, decimal> refunded, int itemId) => refunded.GetValueOrDefault(itemId);

        // A refund receipt becomes a refund of the imported sale it names (refund_for), line by line, under the
        // receipt's own number (LV-<number>) so it is recorded once. A refund whose sale isn't here is skipped.
        private async Task ImportRefundsAsync(LoyverseSyncJob job, LvReceipt[] batch, DateTime? previousStockRead,
            HashSet<Guid> trackedVariants, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var now = DateTime.UtcNow;
                var numbers = batch.Select(RefundNumber).ToList();
                var already = uow.Query<InvoiceRefund>().Where(r => numbers.Contains(r.RefundNumber)).Select(r => r.RefundNumber).ToList().ToHashSet();
                var saleIds = batch.Select(r => SaleSyncId(r.RefundFor!)).Distinct().ToList();
                var invoices = uow.Query<Invoice>().Where(i => saleIds.Contains(i.SyncId)).ToList().ToDictionary(i => i.SyncId);
                var invoiceIds = invoices.Values.Select(i => i.Id).ToList();
                var items = uow.Query<InvoiceItem>().Where(ii => invoiceIds.Contains(ii.InvoiceId)).ToList();
                var refunded = uow.Query<InvoiceItemRefund>().Where(r => invoiceIds.Contains(r.InvoiceId)).ToList()
                    .GroupBy(r => r.InvoiceItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
                var variantIds = batch.SelectMany(r => r.LineItems).Select(l => l.VariantId).Distinct().ToList();
                var products = uow.Query<Product>().Where(p => variantIds.Contains(p.SyncId)).ToList().ToDictionary(p => p.SyncId);

                int created = 0, existed = 0, skipped = 0;
                decimal units = 0;
                var skippedNumbers = new List<string>();
                RefundReason? reason = null;
                AdjustmentReason? stockReason = null;
                var stockChanged = new HashSet<Product>();
                var invoicesChanged = new HashSet<Invoice>();

                foreach (var receipt in batch)
                {
                    var number = RefundNumber(receipt);
                    if (already.Contains(number)) { existed++; continue; }
                    if (!invoices.TryGetValue(SaleSyncId(receipt.RefundFor!), out var invoice)
                        || invoice.StatusId == (int)StatusCollection.InvoiceStatus.Deleted)
                    {
                        skipped++; skippedNumbers.Add(receipt.ReceiptNumber); continue;
                    }

                    // Match every line to a line of the sale with that much left to refund, or skip the refund.
                    var pending = new Dictionary<int, decimal>();
                    var matched = new List<(LvLine Line, InvoiceItem Item, Product Product)>();
                    foreach (var line in receipt.LineItems)
                    {
                        if (!products.TryGetValue(line.VariantId, out var product)) { matched.Clear(); break; }
                        decimal Left(InvoiceItem ii) => ii.Quantity - Refunded(refunded, ii.Id) - pending.GetValueOrDefault(ii.Id);
                        var candidates = items.Where(ii => ii.InvoiceId == invoice.Id && ii.ProductId == product.Id && Left(ii) >= line.Quantity).ToList();
                        var item = candidates.FirstOrDefault(ii => line.Id is Guid lid && ii.SyncId == lid) ?? candidates.FirstOrDefault();
                        if (item == null || line.Quantity <= 0) { matched.Clear(); break; }
                        pending[item.Id] = pending.GetValueOrDefault(item.Id) + line.Quantity;
                        matched.Add((line, item, product));
                    }
                    if (matched.Count != receipt.LineItems.Count) { skipped++; skippedNumbers.Add(receipt.ReceiptNumber); continue; }

                    reason ??= await GetOrCreateRefundReasonAsync(uow, ct);
                    var date = DateTime.SpecifyKind(receipt.ReceiptDate, DateTimeKind.Utc);
                    var restockHere = MovesStock(receipt.CreatedAt ?? receipt.ReceiptDate, previousStockRead);
                    var header = new InvoiceRefund
                    {
                        RefundNumber = number,
                        DateRefunded = date,
                        RefundedByUserId = job.UserId,
                        InvoiceId = invoice.Id,
                        CreatedDate = now,
                        CreatedBy = job.UserId,
                        Notes = $"Imported from Loyverse (refund receipt {receipt.ReceiptNumber} for {receipt.RefundFor!.Trim()})."
                                + (string.IsNullOrWhiteSpace(receipt.Note) ? "" : " " + receipt.Note.Trim()),
                        IsActive = true
                    };
                    foreach (var (line, item, product) in matched)
                    {
                        var tracked = trackedVariants.Contains(line.VariantId);
                        var refundLine = new InvoiceItemRefund
                        {
                            // Lines added through the header aren't stamped with the tenant by the repository.
                            TenantId = job.TenantId,
                            InvoiceItemId = item.Id,
                            InvoiceId = invoice.Id,
                            ProductId = product.Id,
                            DateRefunded = date,
                            Quantity = line.Quantity,
                            Remarks = "",
                            RefundReasonId = reason.Id,
                            // Loyverse puts a refunded item back on the shelf when it tracks its stock.
                            WasRestocked = tracked
                        };
                        header.InvoiceItemRefunds.Add(refundLine);
                        refunded[item.Id] = Refunded(refunded, item.Id) + line.Quantity;

                        if (tracked && restockHere)
                        {
                            stockReason ??= await GetOrCreateAdjustmentReasonAsync(uow, RefundStockReason, true, "Stock restored from a customer refund.", ct);
                            await uow.Repository<Adjustment>().AddAsync(new Adjustment
                            {
                                AdjustmentDate = date,
                                ReasonId = stockReason.Id,
                                Quantity = line.Quantity,
                                ProductId = product.Id,
                                LocationId = invoice.LocationId,
                                Note = $"Restocked from Loyverse refund {receipt.ReceiptNumber}",
                                CreatedBy = job.UserId,
                                CreatedDate = now,
                                IsActive = true,
                                Filenames = "",
                                InvoiceItemRefund = refundLine
                            }, ct);
                            product.CurrentStock += line.Quantity;
                            stockChanged.Add(product);
                            units += line.Quantity;
                        }
                    }
                    await uow.Repository<InvoiceRefund>().AddAsync(header, ct);

                    invoice.HasRefund = true;
                    if (items.Where(ii => ii.InvoiceId == invoice.Id).All(ii => Refunded(refunded, ii.Id) >= ii.Quantity))
                        invoice.StatusId = (int)StatusCollection.InvoiceStatus.Refunded;
                    invoicesChanged.Add(invoice);
                    created++;
                }

                foreach (var product in stockChanged) await uow.Repository<Product>().UpdateAsync(product, ct);
                foreach (var invoice in invoicesChanged) await uow.Repository<Invoice>().UpdateAsync(invoice, ct);
                await uow.SaveChangesAsync(ct);

                if (skippedNumbers.Count > 0)
                    _tracker.Log(job.TenantId, "Refund receipt" + (skippedNumbers.Count == 1 ? " " : "s ") + string.Join(", ", skippedNumbers.Take(10))
                        + (skippedNumbers.Count > 10 ? $" and {skippedNumbers.Count - 10:N0} more" : "")
                        + " skipped: the sale isn't here, or doesn't have those items left to refund.", "warn");
                _tracker.Update(job.TenantId, s =>
                {
                    s.RefundsImported += created; s.RefundsAlreadyThere += existed; s.RefundsSkipped += skipped; s.UnitsRefunded += units;
                });
            }
        }

        // A refund imported earlier and cancelled in Loyverse since: its lines are removed (so the sale can be
        // refunded again and no longer shows as refunded), the refund is kept, inactive, as a record, and, if it
        // was cancelled after the previous stock read, the units it had put back come out again.
        private async Task ReverseCancelledRefundsAsync(LoyverseSyncJob job, LvReceipt[] batch, DateTime? previousStockRead,
            HashSet<Guid> trackedVariants, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var now = DateTime.UtcNow;
                var numbers = batch.Select(RefundNumber).ToList();
                var headers = uow.Query<InvoiceRefund>().Where(r => numbers.Contains(r.RefundNumber)).ToList()
                    .GroupBy(r => r.RefundNumber).ToDictionary(g => g.Key, g => g.First());
                int reversed = 0, ignored = 0;
                decimal units = 0;
                AdjustmentReason? outReason = null;

                await uow.BeginTransactionAsync(ct);
                try
                {
                    foreach (var receipt in batch)
                    {
                        if (!headers.TryGetValue(RefundNumber(receipt), out var header) || !header.IsActive) { ignored++; continue; }
                        var moves = MovesStock(receipt.CancelledAt, previousStockRead);
                        var lines = uow.Query<InvoiceItemRefund>().Where(l => l.InvoiceRefundId == header.Id).ToList();
                        var lineIds = lines.Select(l => l.Id).ToList();
                        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
                        var products = uow.Query<Product>().Where(p => productIds.Contains(p.Id)).ToList().ToDictionary(p => p.Id);
                        var invoice = await uow.Repository<Invoice>().GetByIdAsync(header.InvoiceId, ct);

                        // The restock adjustments stay (they happened), but no longer point at a refund line.
                        foreach (var adjustment in uow.Query<Adjustment>().Where(a => a.InvoiceItemRefundId != null && lineIds.Contains(a.InvoiceItemRefundId.Value)).ToList())
                        {
                            adjustment.InvoiceItemRefundId = null;
                            adjustment.Note = (adjustment.Note ?? "") + " (refund later cancelled in Loyverse)";
                            await uow.Repository<Adjustment>().UpdateAsync(adjustment, ct);
                        }
                        await uow.SaveChangesAsync(ct);

                        foreach (var line in lines)
                        {
                            if (moves && products.TryGetValue(line.ProductId, out var product) && trackedVariants.Contains(product.SyncId))
                            {
                                outReason ??= await GetOrCreateAdjustmentReasonAsync(uow, RefundCancelledReason, false,
                                    "A refund was cancelled in Loyverse, so the units it had put back came out again.", ct);
                                await uow.Repository<Adjustment>().AddAsync(new Adjustment
                                {
                                    AdjustmentDate = DateTime.SpecifyKind(receipt.CancelledAt!.Value, DateTimeKind.Utc),
                                    ReasonId = outReason.Id,
                                    Quantity = line.Quantity,
                                    ProductId = product.Id,
                                    LocationId = invoice?.LocationId ?? job.LocationId,
                                    Note = $"Loyverse refund {receipt.ReceiptNumber} was cancelled.",
                                    CreatedBy = job.UserId,
                                    CreatedDate = now,
                                    IsActive = true,
                                    Filenames = ""
                                }, ct);
                                product.CurrentStock -= line.Quantity;
                                await uow.Repository<Product>().UpdateAsync(product, ct);
                                units -= line.Quantity;
                            }
                            await uow.Repository<InvoiceItemRefund>().DeleteAsync(line.Id, ct);
                        }

                        header.IsActive = false;
                        header.Notes = (header.Notes ?? "") + $" Cancelled in Loyverse on {receipt.CancelledAt:yyyy-MM-dd HH:mm} UTC.";
                        header.UpdatedDate = now;
                        header.UpdatedBy = job.UserId;
                        await uow.Repository<InvoiceRefund>().UpdateAsync(header, ct);
                        await uow.SaveChangesAsync(ct);

                        if (invoice != null)
                        {
                            var left = uow.Query<InvoiceItemRefund>().Where(r => r.InvoiceId == invoice.Id).ToList();
                            invoice.HasRefund = left.Count > 0;
                            if (invoice.StatusId == (int)StatusCollection.InvoiceStatus.Refunded)
                            {
                                var byItem = left.GroupBy(r => r.InvoiceItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
                                var invoiceItems = uow.Query<InvoiceItem>().Where(ii => ii.InvoiceId == invoice.Id).ToList();
                                if (!invoiceItems.All(ii => Refunded(byItem, ii.Id) >= ii.Quantity))
                                    invoice.StatusId = (int)StatusCollection.InvoiceStatus.Completed;
                            }
                            await uow.Repository<Invoice>().UpdateAsync(invoice, ct);
                            await uow.SaveChangesAsync(ct);
                        }
                        reversed++;
                    }
                    await uow.CommitTransactionAsync(ct);
                }
                catch
                {
                    await uow.RollbackTransactionAsync(CancellationToken.None);
                    throw;
                }
                _tracker.Update(job.TenantId, s => { s.RefundsCancelled += reversed; s.CancelledIgnored += ignored; s.UnitsFromCancellations += units; });
            }
        }

        // A sale imported earlier and cancelled in Loyverse since stops counting as a sale (status Deleted, which
        // the dashboard and totals leave out) and, if it was cancelled after the previous stock read, its units go
        // back on the shelf. Never imported: nothing to do. Already reversed: nothing to do again.
        private async Task ReverseCancelledSalesAsync(LoyverseSyncJob job, LvReceipt[] batch, DateTime? previousStockRead,
            HashSet<Guid> trackedVariants, CancellationToken ct)
        {
            var (scope, uow) = Open(job.TenantId);
            using (scope)
            {
                var now = DateTime.UtcNow;
                var syncIds = batch.ToDictionary(r => r.ReceiptNumber, r => SaleSyncId(r.ReceiptNumber));
                var syncList = syncIds.Values.ToList();
                var invoices = uow.Query<Invoice>().Where(i => syncList.Contains(i.SyncId)).ToList().ToDictionary(i => i.SyncId);
                var invoiceIds = invoices.Values.Select(i => i.Id).ToList();
                var items = uow.Query<InvoiceItem>().Where(ii => invoiceIds.Contains(ii.InvoiceId)).ToList();
                var refunded = uow.Query<InvoiceItemRefund>().Where(r => invoiceIds.Contains(r.InvoiceId)).ToList()
                    .GroupBy(r => r.InvoiceItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
                var productIds = items.Select(ii => ii.ProductId).Distinct().ToList();
                var products = uow.Query<Product>().Where(p => productIds.Contains(p.Id)).ToList().ToDictionary(p => p.Id);

                int reversed = 0, ignored = 0;
                decimal units = 0;
                AdjustmentReason? inReason = null;
                var stockChanged = new HashSet<Product>();
                foreach (var receipt in batch)
                {
                    if (!invoices.TryGetValue(syncIds[receipt.ReceiptNumber], out var invoice)
                        || invoice.StatusId == (int)StatusCollection.InvoiceStatus.Deleted) { ignored++; continue; }
                    var moves = MovesStock(receipt.CancelledAt, previousStockRead);
                    foreach (var item in items.Where(ii => ii.InvoiceId == invoice.Id))
                    {
                        item.StatusId = (int)StatusCollection.InvoiceStatus.Deleted;
                        await uow.Repository<InvoiceItem>().UpdateAsync(item, ct);
                        // Units already refunded are back on the shelf; only the rest returns now.
                        var back = item.Quantity - Refunded(refunded, item.Id);
                        if (!moves || back <= 0 || !products.TryGetValue(item.ProductId, out var product) || !trackedVariants.Contains(product.SyncId)) continue;
                        inReason ??= await GetOrCreateAdjustmentReasonAsync(uow, SaleCancelledReason, true,
                            "A sale was cancelled in Loyverse, so its units went back on the shelf.", ct);
                        await uow.Repository<Adjustment>().AddAsync(new Adjustment
                        {
                            AdjustmentDate = DateTime.SpecifyKind(receipt.CancelledAt!.Value, DateTimeKind.Utc),
                            ReasonId = inReason.Id,
                            Quantity = back,
                            ProductId = product.Id,
                            LocationId = invoice.LocationId,
                            Note = $"Loyverse sale {receipt.ReceiptNumber} ({invoice.InvoiceNumber}) was cancelled.",
                            CreatedBy = job.UserId,
                            CreatedDate = now,
                            IsActive = true,
                            Filenames = ""
                        }, ct);
                        product.CurrentStock += back;
                        stockChanged.Add(product);
                        units += back;
                    }
                    invoice.StatusId = (int)StatusCollection.InvoiceStatus.Deleted;
                    invoice.Notes = (invoice.Notes ?? "") + $" Cancelled in Loyverse on {receipt.CancelledAt:yyyy-MM-dd HH:mm} UTC.";
                    invoice.UpdatedDate = now;
                    await uow.Repository<Invoice>().UpdateAsync(invoice, ct);
                    reversed++;
                }
                foreach (var product in stockChanged) await uow.Repository<Product>().UpdateAsync(product, ct);
                await uow.SaveChangesAsync(ct);
                _tracker.Update(job.TenantId, s => { s.SalesCancelled += reversed; s.CancelledIgnored += ignored; s.UnitsFromCancellations += units; });
            }
        }

        // Created inactive: it labels imported refunds, and shouldn't be offered when refunding at the till.
        private static async Task<RefundReason> GetOrCreateRefundReasonAsync(IUnitOfWork uow, CancellationToken ct)
        {
            var found = (await uow.Repository<RefundReason>().FindAsync(r => r.Name == RefundReasonName, ct)).FirstOrDefault();
            if (found != null) return found;
            var created = new RefundReason { Name = RefundReasonName, Description = "A refund made in Loyverse, brought over by the Loyverse sync.", IsActive = false };
            await uow.Repository<RefundReason>().AddAsync(created, ct);
            await uow.SaveChangesAsync(ct);
            return created;
        }

        private static async Task<AdjustmentReason> GetOrCreateAdjustmentReasonAsync(IUnitOfWork uow, string name, bool inbound, string description, CancellationToken ct)
        {
            var found = (await uow.Repository<AdjustmentReason>().FindAsync(r => r.Name == name, ct)).FirstOrDefault();
            if (found != null) return found;
            var created = new AdjustmentReason { Name = name, Description = description, IsActive = true, IsInbound = inbound };
            await uow.Repository<AdjustmentReason>().AddAsync(created, ct);
            await uow.SaveChangesAsync(ct);
            return created;
        }

        // The same receipt number always gives the same SyncId, so a re-run never doubles a sale.
        internal static Guid StableId(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
