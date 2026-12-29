using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Mercurius.E2ETests.Infrastructure;

/// <summary>
/// A tiny stand-in for the Loyverse REST API (api.loyverse.com/v1.0), so the Loyverse sync can be
/// tested end to end without a real Loyverse account. It accepts one token and serves a small shop:
/// two categories, three items (one deleted in Loyverse, one whose stock isn't tracked), stock
/// levels, a POS device and two sales (one with a line discount); a test can add
/// sales, refunds and cancellations made "now". Asked for what changed since a time (updated_at_min) or for some items'
/// stock (variant_ids), it gives only that. The app is pointed here with the Loyverse__BaseUrl setting.
/// </summary>
public sealed class FakeLoyverseServer : IDisposable
{
    public const string Token = "e2e-loyverse-token-123";
    public const string AspirinVariant = "11111111-1111-1111-1111-111111111111";
    public const string CoughVariant = "22222222-2222-2222-2222-222222222222";
    public const string OldVariant = "33333333-3333-3333-3333-333333333333";

    private readonly HttpListener _listener = new();
    private readonly object _gate = new();
    private decimal _aspirinStock, _aspirinPrice;
    private DateTime _aspirinEdited, _aspirinCounted;

    /// <summary>Slows every answer down, so a test can watch the sync page while it is still running.</summary>
    public int ResponseDelayMs { get; set; }
    /// <summary>As when the owner deletes the access token in Loyverse.</summary>
    public bool RefusesToken { get; set; }
    private readonly List<FakeReceipt> _laterReceipts = new();
    private readonly List<string> _requests = new();
    private readonly CancellationTokenSource _stop = new();
    public string BaseUrl { get; }

    public FakeLoyverseServer()
    {
        Reset();
        var port = FreePort();
        BaseUrl = $"http://localhost:{port}/v1.0";
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _ = Task.Run(Loop);
    }

    /// <summary>The shop as it was at first. All tests share this one, so each that changes it or counts on it starts with this.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            (_aspirinStock, _aspirinPrice, _aspirinEdited, _aspirinCounted) = (40, 5, default, default);
            _laterReceipts.Clear();
            _cancelled.Clear();
            _requests.Clear();
            _gcash = RefusesToken = false;
            ResponseDelayMs = 0;
        }
    }

    /// <summary>What it was asked for since the last call, like "items?limit=250&amp;updated_at_min=...".</summary>
    public List<string> TakeRequests()
    {
        lock (_gate)
        {
            var requests = _requests.ToList();
            _requests.Clear();
            return requests;
        }
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    /// <summary>
    /// A sale rung up in Loyverse "now": a receipt Loyverse received just now, and the stock it took.
    /// </summary>
    public void SellAspirinNow(string receiptNumber, int quantity)
    {
        lock (_gate)
        {
            CountAspirin(-quantity);
            _laterReceipts.Add(new FakeReceipt(receiptNumber, "SALE", null, DateTime.UtcNow, quantity, _aspirinPrice, Guid.NewGuid().ToString()));
        }
    }

    /// <summary>A refund of an Aspirin sale made "now", which (like Loyverse) puts the units back in stock.</summary>
    public void RefundAspirinNow(string receiptNumber, string refundFor, int quantity)
    {
        lock (_gate)
        {
            CountAspirin(quantity);
            _laterReceipts.Add(new FakeReceipt(receiptNumber, "REFUND", refundFor, DateTime.UtcNow, quantity, _aspirinPrice, Guid.NewGuid().ToString()));
        }
    }

    /// <summary>
    /// Cancels a receipt "now", as Loyverse Back Office does: a cancelled sale's units go back in stock and
    /// a cancelled refund's come out again (Aspirin only; the cough syrup's stock isn't tracked).
    /// </summary>
    public void CancelReceipt(string receiptNumber)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if (_cancelled.ContainsKey(receiptNumber)) return;
            _cancelled[receiptNumber] = now;
            var later = _laterReceipts.FirstOrDefault(r => r.Number == receiptNumber);
            var (type, quantity, isAspirin) = later != null ? (later.Type, later.Quantity, true)
                : receiptNumber == "9-1001" ? ("SALE", 2, true) : ("SALE", 1, false);
            if (isAspirin) CountAspirin(type == "SALE" ? quantity : -quantity);
        }
    }

    /// <summary>The owner changes the price in Loyverse.</summary>
    public void SetAspirinPrice(decimal price)
    {
        lock (_gate) (_aspirinPrice, _aspirinEdited) = (price, DateTime.UtcNow);
    }

    private void CountAspirin(int difference) => (_aspirinStock, _aspirinCounted) = (_aspirinStock + difference, DateTime.UtcNow);

    private sealed record FakeReceipt(string Number, string Type, string? RefundFor, DateTime At, int Quantity, decimal Price, string LineId);
    private readonly Dictionary<string, DateTime> _cancelled = new();

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    private string Cancelled(string number) => _cancelled.TryGetValue(number, out var at) ? $"\"{Iso(at)}\"" : "null";

    private string Render(FakeReceipt r)
    {
        var at = Iso(r.At);
        var total = r.Quantity * r.Price;
        // A refund line carries the id of the sale line it refunds, as in Loyverse's refund request.
        var lineId = r.RefundFor != null ? _laterReceipts.FirstOrDefault(s => s.Number == r.RefundFor)?.LineId ?? Guid.NewGuid().ToString() : r.LineId;
        return $$"""
            {"receipt_number":"{{r.Number}}","receipt_type":"{{r.Type}}","refund_for":{{(r.RefundFor == null ? "null" : $"\"{r.RefundFor}\"")}},
             "receipt_date":"{{at}}","created_at":"{{at}}","cancelled_at":{{Cancelled(r.Number)}},"total_money":{{total}},
             "note":null,"pos_device_id":"d1",
             "line_items":[{"id":"{{lineId}}","variant_id":"{{AspirinVariant}}","item_name":"Loy Aspirin 500mg","quantity":{{r.Quantity}},"price":{{r.Price}},"cost":2.5,"total_money":{{total}}}],
             "payments":[{"name":"Cash","type":"CASH","money_amount":{{total}}}]}
            """;
    }

    public const string CashInVariant = "44444444-4444-4444-4444-444444444444";
    public const string CashOutVariant = "55555555-5555-5555-5555-555555555555";
    public const string FeeVariant = "66666666-6666-6666-6666-666666666666";
    private bool _gcash;

    /// <summary>
    /// Adds the GCash items (blank price, no stock) and three receipts made "now": a sale paid by GCash (58.50 as
    /// two payments, 50 of it GCash), a cash-in of 1,000 paid in cash and a cash-out of 500 paid by GCash, both with a fee of 15.
    /// </summary>
    public void UseGCash() { lock (_gate) _gcash = true; }

    private static string GCashItem(string variant, string name) =>
        $$"""
        ,{"id":"i-{{variant}}","item_name":"{{name}}","description":null,"track_stock":false,"category_id":null,"deleted_at":null,
           "variants":[{"variant_id":"{{variant}}","sku":"{{name}}","barcode":null,"cost":0,"default_pricing_type":"VARIABLE","default_price":null,
             "stores":[{"store_id":"s1","pricing_type":"VARIABLE","price":null,"low_stock":null}],"deleted_at":null}]}
        """;

    private static string GCashReceipt(string number, decimal total, string payments, params (string Variant, decimal Price)[] lines) =>
        $$"""
        ,{"receipt_number":"{{number}}","receipt_type":"SALE","refund_for":null,"receipt_date":"{{Iso(DateTime.UtcNow)}}","created_at":"{{Iso(DateTime.UtcNow)}}",
           "cancelled_at":null,"total_money":{{total}},"note":null,"pos_device_id":"d1",
           "line_items":[{{string.Join(",", lines.Select(l => $"{{\"id\":\"{Guid.NewGuid()}\",\"variant_id\":\"{l.Variant}\",\"item_name\":\"x\",\"quantity\":1,\"price\":{l.Price},\"cost\":0,\"total_money\":{l.Price}}}"))}}],
           "payments":[{{payments}}]}
        """;

    /// <summary>Stock received in Loyverse (a delivery), with no sale behind it.</summary>
    public void ReceiveAspirin(int quantity)
    {
        lock (_gate) CountAspirin(quantity);
    }

    private void Handle(HttpListenerContext ctx)
    {
        if (ResponseDelayMs > 0) Thread.Sleep(ResponseDelayMs);
        string body;
        var status = 200;
        if (ctx.Request.Headers["Authorization"] != "Bearer " + Token || RefusesToken)
        {
            status = 401;
            body = "{\"errors\":[{\"code\":\"UNAUTHORIZED\"}]}";
        }
        else
        {
            var path = ctx.Request.Url!.AbsolutePath.Replace("/v1.0/", "").Trim('/');
            lock (_gate) _requests.Add(path + Uri.UnescapeDataString(ctx.Request.Url.Query));
            body = path switch
            {
                "merchant" => "{\"id\":\"m1\",\"business_name\":\"E2E Pharmacy\",\"currency\":{\"code\":\"PHP\"}}",
                "categories" => "{\"categories\":[{\"id\":\"c1\",\"name\":\"Loy Pain Relief\"},{\"id\":\"c2\",\"name\":\"Loy Generic Syrup\"}],\"cursor\":null}",
                "items" => !_gcash ? Items : Items.Insert(Items.LastIndexOf("],\"cursor\":null}", StringComparison.Ordinal),
                    GCashItem(CashInVariant, "GCash Cash-in") + GCashItem(CashOutVariant, "GCash Cash-out") + GCashItem(FeeVariant, "GCash Fee")),
                "inventory" => $"{{\"inventory_levels\":[{{\"variant_id\":\"{AspirinVariant}\",\"store_id\":\"s1\",\"in_stock\":{AspirinStock},\"updated_at\":\"{AspirinCountedAt}\"}},{{\"variant_id\":\"{OldVariant}\",\"store_id\":\"s1\",\"in_stock\":0}}],\"cursor\":null}}",
                "pos_devices" => "{\"pos_devices\":[{\"id\":\"d1\",\"name\":\"Front counter\"}],\"cursor\":null}",
                "receipts" => Receipts,
                _ => "{\"errors\":[{\"code\":\"NOT_FOUND\"}]}"
            };
            if (body.Contains("NOT_FOUND")) status = 404;
            else body = OnlyWhatWasAskedFor(body, ctx.Request.QueryString);
        }
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    private string OnlyWhatWasAskedFor(string body, NameValueCollection query)
    {
        var (since, variants) = (query["updated_at_min"], query["variant_ids"]);
        if (since == null && variants == null) return body;
        var answer = JsonNode.Parse(body)!.AsObject();
        var list = answer.First(p => p.Value is JsonArray);
        var asked = list.Value!.AsArray().Where(row => since != null ? ChangedAt(row!) >= DateTime.Parse(since).ToUniversalTime()
            : variants!.Split(',').Contains((string?)row!["variant_id"])).Select(row => row!.DeepClone()).ToArray();
        answer[list.Key] = new JsonArray(asked);
        return answer.ToJsonString();
    }

    private DateTime ChangedAt(JsonNode row)
    {
        lock (_gate)
        {
            if (row["receipt_number"] != null) return new[] { "receipt_date", "created_at", "cancelled_at" }.Max(at => row[at]?.GetValue<DateTime>() ?? default);
            if ((string?)row["variant_id"] == AspirinVariant) return _aspirinCounted;
            return (string?)row["id"] == "i1" ? _aspirinEdited : default;
        }
    }

    // Until something moves it here, it was counted in December.
    private string AspirinCountedAt { get { lock (_gate) return _aspirinCounted == default ? "2026-12-05T03:15:00.000Z" : Iso(_aspirinCounted); } }

    private decimal AspirinStock { get { lock (_gate) return _aspirinStock; } }

    private string Items => $$"""
        {"items":[
          {"id":"i1","item_name":"Loy Aspirin 500mg","description":"Pain","track_stock":true,"category_id":"c1","deleted_at":null,
           "variants":[{"variant_id":"{{AspirinVariant}}","sku":"LOY-ASP","barcode":"4800001","cost":2.5,"default_price":{{_aspirinPrice}},
             "stores":[{"store_id":"s1","price":{{_aspirinPrice}},"low_stock":10}],"deleted_at":null}]},
          {"id":"i2","item_name":"Loy Cough Syrup 60ml (TUSSOL)","description":null,"track_stock":false,"category_id":"c2","deleted_at":null,
           "variants":[{"variant_id":"{{CoughVariant}}","sku":"LOY-COUGH","barcode":null,"cost":40,"default_price":65,
             "stores":[{"store_id":"s1","price":65,"low_stock":0}],"deleted_at":null}]},
          {"id":"i3","item_name":"Loy Old Item","description":null,"track_stock":true,"category_id":"c1","deleted_at":"2026-01-01T00:00:00.000Z",
           "variants":[{"variant_id":"{{OldVariant}}","sku":"LOY-OLD","barcode":null,"cost":1,"default_price":2,
             "stores":[{"store_id":"s1","price":2,"low_stock":0}],"deleted_at":"2026-01-01T00:00:00.000Z"}]}
        ],"cursor":null}
        """;

    private string Receipts
    {
        get
        {
            lock (_gate)
            {
                var later = string.Concat(_laterReceipts.Select(r => "," + Render(r)));
                var initial = InitialReceipts
                    .Replace("\"9-1001\",\"receipt_type\":\"SALE\",\"receipt_date\":\"2026-12-01T09:30:00.000Z\",\"cancelled_at\":null",
                             $"\"9-1001\",\"receipt_type\":\"SALE\",\"receipt_date\":\"2026-12-01T09:30:00.000Z\",\"cancelled_at\":{Cancelled("9-1001")}")
                    .Replace("\"9-1002\",\"receipt_type\":\"SALE\",\"receipt_date\":\"2026-12-02T10:00:00.000Z\",\"cancelled_at\":null",
                             $"\"9-1002\",\"receipt_type\":\"SALE\",\"receipt_date\":\"2026-12-02T10:00:00.000Z\",\"cancelled_at\":{Cancelled("9-1002")}");
                var end = initial.LastIndexOf("],\"cursor\":null}", StringComparison.Ordinal);
                if (_gcash)
                {
                    later += GCashReceipt("9-2001", 58.5m, "{\"name\":\"GCASH\",\"type\":\"OTHER\",\"money_amount\":50},{\"name\":\"Cash\",\"type\":\"CASH\",\"money_amount\":8.5}", (CoughVariant, 58.5m))
                        + GCashReceipt("9-2002", 1015, "{\"name\":\"Cash\",\"type\":\"CASH\",\"money_amount\":1015}", (CashInVariant, 1000), (FeeVariant, 15))
                        + GCashReceipt("9-2003", 515, "{\"name\":\"GCASH\",\"type\":\"OTHER\",\"money_amount\":515}", (CashOutVariant, 500), (FeeVariant, 15));
                }
                return initial.Insert(end, later);
            }
        }
    }

    private static string InitialReceipts => $$"""
        {"receipts":[
          {"receipt_number":"9-1001","receipt_type":"SALE","receipt_date":"2026-12-01T09:30:00.000Z","cancelled_at":null,"total_money":10,
           "note":null,"pos_device_id":"d1",
           "line_items":[{"id":"aaaaaaaa-0000-0000-0000-000000000001","variant_id":"{{AspirinVariant}}","item_name":"Loy Aspirin 500mg","quantity":2,"price":5,"cost":2.5,"total_money":10}],
           "payments":[{"name":"Cash","type":"CASH","money_amount":10}]},
          {"receipt_number":"9-1002","receipt_type":"SALE","receipt_date":"2026-12-02T10:00:00.000Z","cancelled_at":null,"total_money":58.5,
           "note":"discounted","pos_device_id":"d1",
           "line_items":[{"id":"aaaaaaaa-0000-0000-0000-000000000002","variant_id":"{{CoughVariant}}","item_name":"Loy Cough Syrup 60ml (TUSSOL)","quantity":1,"price":65,"cost":40,"total_money":58.5}],
           "payments":[{"name":"GCASH","type":"OTHER","money_amount":58.5}]}
        ],"cursor":null}
        """;

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { /* already stopped */ }
    }
}
