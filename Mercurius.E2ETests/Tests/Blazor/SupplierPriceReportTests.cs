using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// Reports → Supplier price comparison: one row per item, each supplier's latest unit cost side by side,
/// from Received shipments and newer purchase-order quotes, with the cheapest highlighted.
/// </summary>
public class SupplierPriceReportTests : BlazorTestBase
{
    public SupplierPriceReportTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    // Calls the app's own API from the signed-in page (same cookie), returning the parsed JSON.
    private async Task<JsonElement> PostAsync(string url, object body)
    {
        var result = await Page.EvaluateAsync<JsonElement>(
            @"async ([url, body]) => {
                const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
                const text = await r.text();
                if (!r.ok) throw new Error(url + ' ' + r.status + ' ' + text);
                return text ? JSON.parse(text) : null;
            }", new object[] { url, body });
        return result;
    }

    private async Task<int> SupplierAsync(string name) => (await PostAsync("/api/suppliers", new { name })).GetProperty("id").GetInt32();

    private async Task<int> ProductAsync(string name, string sku, decimal lowStock) =>
        (await PostAsync("/api/products", new { name, productCode = sku, currentCostPrice = 10m, markUpPercentage = 50m, lowStockCount = lowStock }))
            .GetProperty("id").GetInt32();

    private Task ReceiveAsync(int supplierId, int productId, decimal qty, decimal cost, int daysAgo) =>
        PostAsync("/api/shipments", new
        {
            syncId = Guid.NewGuid(),
            arrivalDate = DateTime.UtcNow.AddDays(-daysAgo),
            statusId = 2,
            supplierId,
            trackingNumber = $"TRK-{Guid.NewGuid():N}"[..12],
            items = new[] { new { productId, quantity = qty, unitCost = cost, unitSalePrice = cost * 1.5m } }
        });

    [Fact]
    public async Task Report_ShowsEachSuppliersLatestPrice_AndHighlightsTheCheapest()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("reports");

        var stamp = Guid.NewGuid().ToString("N")[..6];
        var alpha = await SupplierAsync($"Alpha Pharma {stamp}");
        var bravo = await SupplierAsync($"Bravo Medical {stamp}");
        var cebu = await SupplierAsync($"Cebu Drug {stamp}");

        var paracetamol = await ProductAsync($"Paracetamol 500mg {stamp}", $"PCM-{stamp}", lowStock: 500);
        var amoxicillin = await ProductAsync($"Amoxicillin 500mg {stamp}", $"AMX-{stamp}", lowStock: 10);
        var cetirizine = await ProductAsync($"Cetirizine 10mg {stamp}", $"CTZ-{stamp}", lowStock: 10);

        // Paracetamol: last bought from Alpha at 2.10 (earlier 1.95), Bravo cheaper at 1.80, Cebu quoted on a PO at 2.00.
        await ReceiveAsync(alpha, paracetamol, 200, 1.95m, daysAgo: 60);
        await ReceiveAsync(bravo, paracetamol, 100, 1.80m, daysAgo: 30);
        await ReceiveAsync(alpha, paracetamol, 200, 2.10m, daysAgo: 5);
        await PostAsync("/api/purchase-orders", new { supplierId = cebu, lines = new[] { new { productId = paracetamol, quantity = 100m, estimatedUnitCost = 2.00m } } });
        // Amoxicillin: Cebu cheapest and last bought; Bravo dearer.
        await ReceiveAsync(bravo, amoxicillin, 50, 9.50m, daysAgo: 40);
        await ReceiveAsync(cebu, amoxicillin, 50, 8.75m, daysAgo: 3);
        // Cetirizine: one supplier only.
        await ReceiveAsync(alpha, cetirizine, 80, 3.20m, daysAgo: 10);

        await GotoAppAsync("reports");
        await Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Open" }).First.ClickAsync();
        await Page.WaitForURLAsync("**/reports/supplier-prices");
        await SearchAsync("Search item or SKU", stamp);

        var table = Page.Locator("#supplierPriceTable");
        var rows = table.Locator("tbody tr");
        await Assertions.Expect(rows).ToHaveCountAsync(3, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        var pcm = rows.Filter(new LocatorFilterOptions { HasTextString = "Paracetamol" });
        // Latest price per supplier: Alpha's newest delivery, not its older cheaper one; Cebu's PO quote.
        await Assertions.Expect(pcm.Locator(".sp-cheapest")).ToContainTextAsync("₱1.80");
        await Assertions.Expect(pcm).ToContainTextAsync("₱2.10");
        await Assertions.Expect(pcm).ToContainTextAsync("₱2.00");
        await Assertions.Expect(pcm.Locator(".sp-best")).ToContainTextAsync($"Bravo Medical {stamp}");
        await Assertions.Expect(pcm.Locator(".sp-best")).ToContainTextAsync($"₱0.30 less per unit than Alpha Pharma {stamp}");
        await Assertions.Expect(pcm.Locator(".sp-low")).Not.ToHaveCountAsync(0);   // 500 received, low level 500

        var amx = rows.Filter(new LocatorFilterOptions { HasTextString = "Amoxicillin" });
        await Assertions.Expect(amx.Locator(".sp-cheapest")).ToContainTextAsync("₱8.75");
        await Assertions.Expect(rows.Filter(new LocatorFilterOptions { HasTextString = "Cetirizine" }).Locator(".sp-best")).ToContainTextAsync("Only supplier");

        await Page.SetViewportSizeAsync(1366, 800);
        Directory.CreateDirectory(ScreenshotDir);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "supplier-prices.png"), FullPage = true });

        // Biggest saving first; then the filters.
        await SelectOptionAsync("Sort by", "Biggest saving");
        await Assertions.Expect(rows.First).ToContainTextAsync("Paracetamol");

        await Page.GetByText("Sold by 2+ suppliers").ClickAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Page.GetByText("Low stock only").ClickAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await Assertions.Expect(rows.First).ToContainTextAsync("Paracetamol");

        // iPad landscape: the table scrolls sideways inside its card with the item column pinned.
        await Page.GetByText("Low stock only").ClickAsync();
        await Page.GetByText("Sold by 2+ suppliers").ClickAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(3);
        await Page.SetViewportSizeAsync(1024, 768);
        await Page.WaitForTimeoutAsync(400);   // let the switches finish animating
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDir, "supplier-prices-ipad.png") });

        await AssertNoBlazorErrorAsync();
    }

    private static string ScreenshotDir =>
        Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir ? dir : Path.Combine(Path.GetTempPath(), "mercurius-e2e-screens");
}
