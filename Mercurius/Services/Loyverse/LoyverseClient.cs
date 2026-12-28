using System.Net;
using System.Text.Json;

namespace Mercurius.Services.Loyverse
{
    /// <summary>Loyverse refused the access token (wrong, expired or deleted).</summary>
    public sealed class LoyverseAuthException : Exception
    {
        public LoyverseAuthException() : base("Loyverse did not accept the access token. Check it in Loyverse Back Office, under Access tokens.") { }
    }

    /// <summary>The Loyverse plan doesn't allow this (e.g. sales older than 31 days without Unlimited sales history).</summary>
    public sealed class LoyversePlanException : Exception
    {
        public LoyversePlanException(string message) : base(message) { }
    }

    /// <summary>
    /// Reads from the Loyverse REST API (https://api.loyverse.com/v1.0) with a personal access token.
    /// Read-only: this app never writes to Loyverse. Lists are paged with a cursor; a 429 (rate limit)
    /// waits and tries again.
    /// </summary>
    public sealed class LoyverseClient
    {
        private readonly HttpClient _http;
        private readonly TimeSpan _retryDelay;
        private readonly TimeSpan _pause;

        public static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true
        };

        public LoyverseClient(HttpClient http, IConfiguration config)
        {
            _http = http;
            var baseUrl = (config["Loyverse:BaseUrl"] ?? "https://api.loyverse.com/v1.0").TrimEnd('/') + "/";
            _http.BaseAddress = new Uri(baseUrl);
            _http.Timeout = TimeSpan.FromSeconds(90);
            _retryDelay = TimeSpan.FromSeconds(config.GetValue("Loyverse:RetryDelaySeconds", 5));
            _pause = TimeSpan.FromMilliseconds(config.GetValue("Loyverse:PauseMilliseconds", 300));
        }

        public async Task<LvMerchant?> GetMerchantAsync(string token, CancellationToken ct)
        {
            using var doc = await GetAsync(token, "merchant", null, ct);
            // The merchant endpoint returns the merchant itself, but be tolerant of a list wrapper.
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("business_name", out _))
            {
                foreach (var p in root.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0)
                        return p.Value[0].Deserialize<LvMerchant>(Json);
            }
            return root.Deserialize<LvMerchant>(Json);
        }

        /// <summary>
        /// Every record of a list endpoint, following the cursor to the end. <paramref name="onPage"/> is told
        /// before each page is requested (page number, records so far) and <paramref name="onWait"/> whenever
        /// Loyverse throttles us or a request has to be retried, so the sync page can say what is going on.
        /// <paramref name="filter"/> asks for part of the list: <see cref="ChangedSince"/> or <see cref="OfVariants"/>.
        /// </summary>
        public async Task<List<T>> GetAllAsync<T>(string token, string path, bool showDeleted, CancellationToken ct,
            Action<string>? onPlanLimit = null, Action<int, int>? onPage = null, Action<string>? onWait = null, string? filter = null)
        {
            var all = new List<T>();
            string? cursor = null;
            var page = 0;
            do
            {
                page++;
                onPage?.Invoke(page, all.Count);
                var query = new List<string> { "limit=250" };
                if (filter != null) query.Add(filter);
                if (showDeleted) query.Add("show_deleted=true");
                if (cursor != null) query.Add("cursor=" + Uri.EscapeDataString(cursor));
                JsonDocument doc;
                try
                {
                    doc = await GetAsync(token, path, string.Join("&", query), ct, onWait);
                }
                catch (LoyversePlanException ex) when (onPlanLimit != null)
                {
                    // Keep what came before the plan's limit (older sales need a paid history plan).
                    onPlanLimit(ex.Message);
                    break;
                }
                using var _ = doc;
                var root = doc.RootElement;
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                    foreach (var element in prop.Value.EnumerateArray())
                    {
                        var row = element.Deserialize<T>(Json);
                        if (row != null) all.Add(row);
                    }
                    break;
                }
                cursor = root.TryGetProperty("cursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            }
            while (!string.IsNullOrEmpty(cursor));
            return all;
        }

        public static string ChangedSince(DateTime utc) =>
            "updated_at_min=" + utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Loyverse refuses addresses with much more than 50 ids.</summary>
        public const int MaxVariants = 40;
        public static string OfVariants(IEnumerable<Guid> variants) => "variant_ids=" + string.Join(",", variants);

        private async Task<JsonDocument> GetAsync(string token, string path, string? query, CancellationToken ct, Action<string>? onWait = null)
        {
            var url = path + (string.IsNullOrEmpty(query) ? "" : "?" + query);
            const int maxAttempts = 6;
            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new("Bearer", token);
                request.Headers.Accept.ParseAdd("application/json");
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, ct);
                }
                catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested && attempt < maxAttempts - 1)
                {
                    // A dropped connection or a timeout: wait and try the same page again.
                    var wait = _retryDelay * (attempt + 1);
                    onWait?.Invoke($"Loyverse didn't answer ({(ex is TaskCanceledException ? "timed out" : "connection problem")}); trying again in {wait.TotalSeconds:0}s (attempt {attempt + 2} of {maxAttempts})");
                    await Task.Delay(wait, ct);
                    continue;
                }
                using var _ = response;
                if ((response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500) && attempt < maxAttempts - 1)
                {
                    var wait = _retryDelay * (attempt + 1);
                    onWait?.Invoke(response.StatusCode == HttpStatusCode.TooManyRequests
                        ? $"Loyverse asked us to slow down; waiting {wait.TotalSeconds:0}s before the next request"
                        : $"Loyverse had a server error ({(int)response.StatusCode}); trying again in {wait.TotalSeconds:0}s (attempt {attempt + 2} of {maxAttempts})");
                    await Task.Delay(wait, ct);
                    continue;
                }
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new LoyverseAuthException();
                if (response.StatusCode == HttpStatusCode.PaymentRequired)
                    throw new LoyversePlanException("Your Loyverse plan only returns the last 31 days of sales (upgrade to Unlimited sales history for more).");
                response.EnsureSuccessStatusCode();
                var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (_pause > TimeSpan.Zero) await Task.Delay(_pause, ct);
                return doc;
            }
        }
    }

    public sealed class LvMerchant { public string? BusinessName { get; set; } }
    public sealed class LvCategory { public string Id { get; set; } = ""; public string Name { get; set; } = ""; }
    public sealed class LvDevice { public string Id { get; set; } = ""; public string? Name { get; set; } }

    public sealed class LvItem
    {
        public string Id { get; set; } = "";
        public string ItemName { get; set; } = "";
        public string? Description { get; set; }
        public bool TrackStock { get; set; }
        public string? CategoryId { get; set; }
        public DateTime? DeletedAt { get; set; }
        // Bumped whenever the item is saved in Loyverse (its edit screen), not by sales or inventory documents.
        public DateTime? UpdatedAt { get; set; }
        public List<LvVariant> Variants { get; set; } = new();
    }

    public sealed class LvVariant
    {
        public Guid VariantId { get; set; }
        public string? Sku { get; set; }
        public string? Barcode { get; set; }
        public decimal? Cost { get; set; }
        public decimal? DefaultPrice { get; set; }
        public string? Option1Value { get; set; }
        public string? Option2Value { get; set; }
        public string? Option3Value { get; set; }
        public DateTime? CreatedAt { get; set; }
        public DateTime? DeletedAt { get; set; }
        public List<LvVariantStore> Stores { get; set; } = new();
    }

    public sealed class LvVariantStore { public decimal? Price { get; set; } public decimal? LowStock { get; set; } }
    public sealed class LvStock
    {
        public Guid VariantId { get; set; }
        public decimal? InStock { get; set; }
        // When this store's count last changed in Loyverse. Loyverse's API doesn't say who changed it, or how.
        public DateTime? UpdatedAt { get; set; }
    }

    public sealed class LvReceipt
    {
        public string ReceiptNumber { get; set; } = "";
        public string? ReceiptType { get; set; }
        public DateTime ReceiptDate { get; set; }
        // When Loyverse's server received it (an offline till can send a receipt hours after its date).
        public DateTime? CreatedAt { get; set; }
        public DateTime? CancelledAt { get; set; }
        // On a REFUND receipt: the number of the sale it refunds.
        public string? RefundFor { get; set; }
        public decimal TotalMoney { get; set; }
        public string? Note { get; set; }
        public string? PosDeviceId { get; set; }
        public List<LvLine> LineItems { get; set; } = new();
        public List<LvPayment> Payments { get; set; } = new();
    }

    public sealed class LvLine
    {
        public Guid? Id { get; set; }
        public Guid VariantId { get; set; }
        public string? ItemName { get; set; }
        public decimal Quantity { get; set; }
        public decimal Price { get; set; }
        public decimal? Cost { get; set; }
        public decimal TotalMoney { get; set; }
    }

    public sealed class LvPayment { public string? Name { get; set; } public string? Type { get; set; } public decimal MoneyAmount { get; set; } }
}
