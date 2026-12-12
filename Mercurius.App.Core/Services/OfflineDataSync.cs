using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mercurius.Shared.Common;
using Mercurius.Shared.Customers;
using Mercurius.Shared.Invoices;
using Mercurius.Shared.PurchaseOrders;
using Mercurius.Shared.Suppliers;
using Microsoft.Extensions.Logging;

namespace Mercurius.App.Core.Services
{
    /// <summary>
    /// Downloads what the app needs to work offline before the connection drops, so a page works
    /// offline even if nobody opened it on this device: right after sign-in, when the app opens, and
    /// every few minutes while signed in.
    ///   - list rows (invoices of the last <see cref="InvoiceDays"/> days, all customers, all suppliers)
    ///     go into the records table, where <see cref="OfflineListQueries"/> searches and pages them offline;
    ///   - the detail of each recent invoice and each purchase order is fetched through
    ///     <see cref="SavedResponsesHandler"/>, so it's saved under the exact address the page asks for;
    ///     only again when its list row changed (a refund, a payment, a status change);
    ///   - a few single addresses every page needs (profile, dashboard).
    /// A list the user isn't allowed to see (403) is skipped. Nothing here writes to the server.
    /// </summary>
    public sealed class OfflineDataSync : IDisposable
    {
        public const int InvoiceDays = 30;
        public const int InvoiceDetailDays = 7;
        public const int MaxDetailsPerRun = 400;
        private const int PageSize = 200;
        private const int MaxPages = 50;
        public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

        public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly AppDatabase _db;
        private readonly AppSession _session;
        private readonly HttpClient _http;
        private readonly ILogger<OfflineDataSync> _logger;
        private readonly Mercurius.Client.Services.SyncActivity _activity;
        private readonly SemaphoreSlim _running = new(1, 1);
        private Timer? _timer;

        public OfflineDataSync(AppDatabase db, AppSession session, AppOptions options, ILogger<OfflineDataSync> logger,
            Mercurius.Client.Services.SyncActivity activity)
        {
            _activity = activity;
            _db = db;
            _session = session;
            _logger = logger;
            _http = new HttpClient(new BearerTokenHandler(session)
            {
                InnerHandler = new SavedResponsesHandler(db, session, options) { InnerHandler = new HttpClientHandler() }
            })
            {
                BaseAddress = options.ServerBaseUrl,
                Timeout = TimeSpan.FromSeconds(60)
            };
        }

        public DateTime? LastSuccessUtc { get; private set; }
        public bool IsRunning => _running.CurrentCount == 0;
        public event Action? Changed;

        /// <summary>Starts the timer (once) and a first run. Signing in starts a run straight away.</summary>
        public void Start()
        {
            if (_timer != null) return;
            _session.Changed += () => { if (_session.Token != null) _ = RunAsync(); };
            _timer = new Timer(_ => _ = RunAsync(), null, TimeSpan.FromSeconds(3), Interval);
        }

        public async Task RunAsync(CancellationToken ct = default)
        {
            if (_session.Token == null || _session.UserId == null) return;
            if (!await _running.WaitAsync(0, ct)) return;   // one run at a time
            Changed?.Invoke();
            var userId = _session.UserId;
            var busy = _activity.Begin("Downloading invoices, customers and orders for offline use");
            try
            {
                await WarmAsync("api/account/me", ct);
                await WarmAsync($"api/dashboard?utcOffsetMinutes={(int)DateTimeOffset.Now.Offset.TotalMinutes}", ct);
                await WarmAsync("api/dashboard/layout", ct);

                var today = DateTime.Today;
                var offset = (int)DateTimeOffset.Now.Offset.TotalMinutes;
                var invoices = await DownloadListAsync<InvoiceListItemDto>(userId, OfflineListQueries.Invoices, page =>
                    $"api/invoice-list?search=&page={page}&pageSize={PageSize}&sortBy=date&desc=true" +
                    $"&from={today.AddDays(-InvoiceDays):yyyy-MM-dd}&to={today:yyyy-MM-dd}&utcOffsetMinutes={offset}",
                    i => i.Id, ct);
                await DownloadListAsync<CustomerListItemDto>(userId, OfflineListQueries.Customers,
                    page => $"api/customers?search=&page={page}&pageSize={PageSize}", c => c.Id, ct);
                await DownloadListAsync<SupplierListItemDto>(userId, OfflineListQueries.Suppliers,
                    page => $"api/suppliers?search=&page={page}&pageSize={PageSize}", s => s.Id, ct);

                var details = 0;
                if (invoices != null)
                {
                    var since = DateTime.UtcNow.AddDays(-InvoiceDetailDays);
                    foreach (var (item, changed) in invoices.Where(x => x.Item.InvoiceDate >= since))
                    {
                        if (details >= MaxDetailsPerRun) break;
                        var url = $"api/invoice-list/{item.Id}";
                        if (!changed && await IsSavedAsync(userId, url)) continue;
                        await WarmAsync(url, ct);
                        details++;
                    }
                }

                var orders = await GetAsync<ListResultDto<PurchaseOrderListItemDto>>("api/purchase-orders", ct);
                foreach (var order in orders?.Items ?? new())
                {
                    if (details >= MaxDetailsPerRun) break;
                    var url = $"api/purchase-orders/{order.Id}";
                    var key = JsonSerializer.Serialize(order, Json);
                    if (await GetSettingForRecordAsync(userId, "po", order.Id) == key && await IsSavedAsync(userId, url)) continue;
                    if (await WarmAsync(url, ct)) await SetSettingForRecordAsync(userId, "po", order.Id, key);
                    details++;
                }

                LastSuccessUtc = DateTime.UtcNow;
                await _db.SetSettingAsync($"offline-data:{userId}:last-sync", LastSuccessUtc.Value.ToString("o", CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // No connection or a slow one: try again at the next run.
                _logger.LogInformation(ex, "Offline data download stopped");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Offline data download failed");
            }
            finally
            {
                busy.Dispose();
                _running.Release();
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// Every page of a list, replacing what's stored for that kind. Returns each row and whether
        /// it's new or different from the stored copy, or null if the list isn't available (403/404).
        /// </summary>
        private async Task<List<(T Item, bool Changed)>?> DownloadListAsync<T>(string userId, string kind,
            Func<int, string> url, Func<T, int> id, CancellationToken ct)
        {
            var rows = new List<(T, string)>();
            for (var page = 1; page <= MaxPages; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url(page));
                request.Headers.TryAddWithoutValidation("X-Mercurius-Offline-Fallback", "none");
                using var response = await _http.SendAsync(request, ct);
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<PagedRows<T>>(Json, ct) ?? new PagedRows<T>();
                rows.AddRange(result.Items.Select(i => (i, JsonSerializer.Serialize(i, Json))));
                if (result.Items.Count < PageSize || rows.Count >= result.Total) break;
            }

            var stored = await LoadJsonByIdAsync(userId, kind);
            var now = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            await using var connection = await _db.OpenAsync();
            await using var tx = (Microsoft.Data.Sqlite.SqliteTransaction)await connection.BeginTransactionAsync(ct);
            await AppDatabase.ExecuteAsync(connection, "DELETE FROM records WHERE user_id = $user AND kind = $kind",
                ("$user", userId), ("$kind", kind));
            foreach (var (item, json) in rows)
            {
                await AppDatabase.ExecuteAsync(connection,
                    "INSERT OR REPLACE INTO records (user_id, kind, id, json, synced_utc) VALUES ($user, $kind, $id, $json, $now)",
                    ("$user", userId), ("$kind", kind), ("$id", id(item)), ("$json", json), ("$now", now));
            }
            await AppDatabase.ExecuteAsync(connection, "INSERT OR REPLACE INTO settings (key, value) VALUES ($key, $now)",
                ("$key", OfflineListQueries.SyncedKey(userId, kind)), ("$now", now));
            await tx.CommitAsync(ct);

            return rows.Select(r => (r.Item1, !stored.TryGetValue(id(r.Item1), out var old) || old != r.Item2)).ToList();
        }

        private async Task<Dictionary<int, string>> LoadJsonByIdAsync(string userId, string kind)
        {
            var result = new Dictionary<int, string>();
            await using var connection = await _db.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT id, json FROM records WHERE user_id = $user AND kind = $kind";
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$kind", kind);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) result[reader.GetInt32(0)] = reader.GetString(1);
            return result;
        }

        private async Task<bool> IsSavedAsync(string userId, string url)
        {
            await using var connection = await _db.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM responses WHERE user_id = $user AND url = $url";
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$url", "/" + url);
            return await command.ExecuteScalarAsync() != null;
        }

        private Task<string?> GetSettingForRecordAsync(string userId, string kind, int id) =>
            _db.GetSettingAsync($"offline-data:{userId}:{kind}:{id}");

        private Task SetSettingForRecordAsync(string userId, string kind, int id, string value) =>
            _db.SetSettingAsync($"offline-data:{userId}:{kind}:{id}", value);

        /// <summary>GET through the saving handler, so the answer is kept for that exact address.</summary>
        private async Task<bool> WarmAsync(string url, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Mercurius-Offline-Fallback", "none");
            using var response = await _http.SendAsync(request, ct);
            return response.IsSuccessStatusCode;
        }

        private async Task<T?> GetAsync<T>(string url, CancellationToken ct) where T : class
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Mercurius-Offline-Fallback", "none");
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<T>(Json, ct);
        }

        public void Dispose()
        {
            _timer?.Dispose();
            _http.Dispose();
        }

        private sealed class PagedRows<T>
        {
            public List<T> Items { get; set; } = new();
            public int Total { get; set; }
        }
    }
}
