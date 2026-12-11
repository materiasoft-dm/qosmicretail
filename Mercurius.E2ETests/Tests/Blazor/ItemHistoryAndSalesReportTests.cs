using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// The item page's History tab (sales, refunds, adjustments, deliveries, creation, newest first, filterable)
/// and the two sales reports: Item sales history and Top-selling items.
/// </summary>
public class ItemHistoryAndSalesReportTests : BlazorTestBase
{
    public ItemHistoryAndSalesReportTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private async Task<JsonElement> SendAsync(string method, string url, object? body = null)
    {
        return await Page.EvaluateAsync<JsonElement>(
            @"async ([method, url, body]) => {
                const r = await fetch(url, { method, headers: { 'Content-Type': 'application/json' }, body: body ? JSON.stringify(body) : undefined });
                const text = await r.text();
                if (!r.ok) throw new Error(url + ' ' + r.status + ' ' + text);
                return text ? JSON.parse(text) : null;
            }", new object?[] { method, url, body });
    }

    private Task<JsonElement> PostAsync(string url, object body) => SendAsync("POST", url, body);

    private async Task<int> ProductAsync(string name, string sku, decimal cost) =>
        (await PostAsync("/api/products", new { name, productCode = sku, currentCostPrice = cost, markUpPercentage = 50m, lowStockCount = 5m }))
            .GetProperty("id").GetInt32();

    // A sale rung up on a till at a given time (the offline-sale path keeps the ticket's price and time).
    private async Task<int> SellAsync(int productId, int quantity, decimal unitPrice, DateTime whenUtc) =>
        (await PostAsync("/api/sales/offline-sync", new
        {
            syncId = Guid.NewGuid(),
            createdAtUtc = whenUtc,
            paymentMethod = "Cash",
            amountReceived = quantity * unitPrice,
            items = new[] { new { productId, quantity, unitPrice } }
        })).GetProperty("invoiceId").GetInt32();

    [Fact]
    public async Task ItemHistory_AndSalesReports_ShowWhatHappenedToTheItem()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("reports");

        var stamp = Guid.NewGuid().ToString("N")[..6];
        var supplierId = (await PostAsync("/api/suppliers", new { name = $"Luzon Pharma {stamp}" })).GetProperty("id").GetInt32();
        var biogesic = await ProductAsync($"Biogesic 500mg {stamp}", $"BIO-{stamp}", cost: 10m);
        var vitaminC = await ProductAsync($"Vitamin C 500mg {stamp}", $"VTC-{stamp}", cost: 2m);

        // Delivery 8 days ago, then sales over the week.
        var now = DateTime.UtcNow;
        await PostAsync("/api/shipments", new
        {
            syncId = Guid.NewGuid(), arrivalDate = now.AddDays(-8), statusId = 2, supplierId, trackingNumber = $"DR-{stamp}",
            items = new[]
            {
                new { productId = biogesic, quantity = 100m, unitCost = 10m, unitSalePrice = 15m },
                new { productId = vitaminC, quantity = 100m, unitCost = 2m, unitSalePrice = 5m }
            }
        });
        var refundedSale = await SellAsync(biogesic, 4, 15m, now.AddDays(-3));
        await SellAsync(biogesic, 2, 15m, now.AddDays(-1));
        await SellAsync(biogesic, 1, 15m, now.AddMinutes(-5));
        await SellAsync(vitaminC, 10, 5m, now.AddMinutes(-4));

        // One unit of the 4-unit sale comes back.
        var reasonId = (await PostAsync("/api/refund-reasons", new { name = $"Wrong item {stamp}" })).GetProperty("id").GetInt32();
        var invoice = await SendAsync("GET", $"/api/invoice-list/{refundedSale}");
        var line = invoice.GetProperty("items").EnumerateArray().First();
        await PostAsync("/api/invoice-list/refund", new { invoiceItemId = line.GetProperty("invoiceItemId").GetInt32(), quantity = 1, refundReasonId = reasonId, restock = true });

        // Three damaged units written off.
        var damaged = (await PostAsync("/api/adjustment-reasons", new { name = $"Damaged {stamp}", isInbound = false })).GetProperty("id").GetInt32();
        await PostAsync("/api/adjustments", new { productId = biogesic, reasonId = damaged, quantity = 3m, note = "Box dropped in the stockroom" });

        // ---- History tab
        await GotoAppAsync($"products/{biogesic}");
        await Page.GetByRole(AriaRole.Tab, new PageGetByRoleOptions { Name = "History" }).ClickAsync();
        await Page.WaitForURLAsync("**tab=history*");
        var events = Page.Locator("#historyTimeline .ph-event");
        // Created, received (which also set the sale price: an edit), 3 sales, refund, adjustment.
        await Assertions.Expect(events).ToHaveCountAsync(8, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(events.First).ToContainTextAsync("Stock removed");      // newest first
        await Assertions.Expect(events.First).ToContainTextAsync("Box dropped in the stockroom");
        await Assertions.Expect(events.First).ToContainTextAsync("−3");
        await Assertions.Expect(Page.Locator("#historyTimeline")).ToContainTextAsync($"Received from Luzon Pharma {stamp}");
        await Assertions.Expect(Page.Locator("#historyTimeline")).ToContainTextAsync("Item created");
        await Assertions.Expect(Page.Locator("#historyTimeline .ph-event[data-kind='edit']").First).ToContainTextAsync("Sale price: — → 15.00");
        await Assertions.Expect(Page.Locator("#historyTimeline .ph-event[data-kind='sale']")).ToHaveCountAsync(3);
        var refund = Page.Locator("#historyTimeline .ph-event[data-kind='refund']");
        await Assertions.Expect(refund).ToContainTextAsync("Refunded, back on the shelf");
        await Assertions.Expect(refund).ToContainTextAsync($"Wrong item {stamp}");
        await Assertions.Expect(refund).ToContainTextAsync("+1");
        await Assertions.Expect(refund).ToContainTextAsync("₱15.00");
        await AssertNoBlazorErrorAsync();

        Directory.CreateDirectory(ScreenshotDir);
        await Page.SetViewportSizeAsync(390, 844);
        await Page.WaitForTimeoutAsync(300);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "history-phone.png") });
        await Page.SetViewportSizeAsync(1024, 768);
        await Page.WaitForTimeoutAsync(300);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "history-ipad.png") });

        // Filter to refunds only.
        await Page.Locator("#historyKinds button[data-kind='refund']").ClickAsync();
        await Assertions.Expect(events).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(events.First).ToHaveAttributeAsync("data-kind", "refund");

        // ---- Item sales history (from the item page's Sales button)
        await GotoAppAsync($"products/{biogesic}");
        await Page.Locator("a[href^='reports/item-sales']").ClickAsync();
        await Page.WaitForURLAsync("**/reports/item-sales?productId=*");
        var rows = Page.Locator("#itemSalesTable tbody tr");
        await Assertions.Expect(rows).ToHaveCountAsync(3, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        var summary = Page.Locator("#itemSalesSummary");
        await Assertions.Expect(summary.Locator(".rep-tile").Filter(new LocatorFilterOptions { HasTextString = "Units sold" }).Locator(".rep-tile-value"))
            .ToHaveTextAsync("6");                                                    // 7 sold, 1 refunded
        await Assertions.Expect(summary).ToContainTextAsync("₱90.00");                // 6 × 15
        await Assertions.Expect(summary).ToContainTextAsync("after ₱15.00 refunded");
        await Assertions.Expect(rows.Nth(2)).ToContainTextAsync("1 · ₱15.00");        // the oldest sale had the refund
        await Assertions.Expect(Page.Locator("#itemSalesChart .rep-bar-slot")).ToHaveCountAsync(30);  // last 30 days, one bar a day
        await AssertNoBlazorErrorAsync();

        await Page.SetViewportSizeAsync(1024, 768);
        await Page.WaitForTimeoutAsync(300);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "item-sales-ipad.png"), FullPage = true });
        await Page.SetViewportSizeAsync(390, 844);
        await Page.WaitForTimeoutAsync(300);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "item-sales-phone.png"), FullPage = true });
        await Page.SetViewportSizeAsync(1366, 800);

        // ---- Top-selling items: by money Biogesic leads (₱90 vs ₱50), by units Vitamin C (10 vs 6).
        await GotoAppAsync("reports/top-items?range=7d");
        await SearchAsync("Search item or SKU", stamp);
        var top = Page.Locator("#topItemsTable tbody tr");
        await Assertions.Expect(top).ToHaveCountAsync(2, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(top.First).ToContainTextAsync("Biogesic");
        await Assertions.Expect(top.First).ToContainTextAsync("₱90.00");
        await Assertions.Expect(top.First).ToContainTextAsync("1 refunded");
        await Assertions.Expect(Page.Locator("#topItemsSummary")).ToContainTextAsync("₱140.00");
        await SelectOptionAsync("Rank by", "Units sold");
        await Assertions.Expect(top.First).ToContainTextAsync("Vitamin C");
        await AssertNoBlazorErrorAsync();

        await SelectOptionAsync("Rank by", "Net sales (₱)");
        await SearchAsync("Search item or SKU", "");   // show everything sold, not only this test's items
        await Page.SetViewportSizeAsync(1024, 768);
        await Page.WaitForTimeoutAsync(400);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "top-items-ipad.png"), FullPage = true });
        await Page.SetViewportSizeAsync(390, 844);
        await Page.WaitForTimeoutAsync(400);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "top-items-phone.png"), FullPage = true });

        // Clicking an item opens its own sales history for the same dates.
        await SearchAsync("Search item or SKU", stamp);
        await top.First.GetByRole(AriaRole.Link).ClickAsync();
        await Page.WaitForURLAsync($"**/reports/item-sales?productId={biogesic}&range=7d");
        await Assertions.Expect(rows).ToHaveCountAsync(3, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
    }

    private static string ScreenshotDir =>
        Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir ? dir : Path.Combine(Path.GetTempPath(), "mercurius-e2e-screens");
}
