using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

public class DashboardTests : BlazorTestBase
{
    public DashboardTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    [Fact]
    public async Task Dashboard_LoadsAfterLogin()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        await Assertions.Expect(Page).ToHaveTitleAsync(
            new System.Text.RegularExpressions.Regex("Dashboard", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

        // The KPI strip is driven by the dashboard API, so its presence means the data arrived.
        await Assertions.Expect(Page.Locator(".kpi").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

        var content = await Page.ContentAsync();
        Assert.DoesNotContain("error occurred while processing your request", content, StringComparison.OrdinalIgnoreCase);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Dashboard_EditTargetsIcon_SavesBranchTargets()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        var daily = Page.Locator("[data-widget='DailySalesWidget']");
        // The pencil only shows while customizing the dashboard.
        await Assertions.Expect(daily.Locator(".edit-targets")).ToHaveCountAsync(0);
        await Page.Locator("#customizeDashboard").ClickAsync();
        await daily.Locator(".edit-targets").ClickAsync();

        var dialog = Page.Locator(".mud-dialog");
        await Assertions.Expect(dialog.GetByRole(AriaRole.Heading, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Sales targets") })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        // Only the targets: the rest of the branch form stays out of the way.
        await Assertions.Expect(dialog.GetByLabel("Branch name")).ToHaveCountAsync(0);

        await dialog.GetByLabel("Daily sales target").FillAsync("5000");
        await dialog.GetByLabel("Monthly sales target").FillAsync("150000");
        await dialog.GetByLabel("Monthly sales target").PressAsync("Tab");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await Assertions.Expect(daily.Locator(".target-goal")).ToContainTextAsync("₱5,000.00", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("[data-widget='PreviousMonthSalesWidget'] .target-goal")).ToContainTextAsync("₱150,000.00");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Dashboard_DailySalesTrend_ShowsLast30DaysAgainstTarget()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        async Task<System.Text.Json.JsonElement> PostAsync(string url, object body) =>
            await Page.EvaluateAsync<System.Text.Json.JsonElement>(
                @"async ([url, body]) => {
                    const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
                    const text = await r.text();
                    if (!r.ok) throw new Error(url + ' ' + r.status + ' ' + text);
                    return text ? JSON.parse(text) : null;
                }", new object[] { url, body });

        var stamp = Guid.NewGuid().ToString("N")[..6];
        var productId = (await PostAsync("/api/products", new { name = $"Trend item {stamp}", productCode = $"TR-{stamp}", currentCostPrice = 10m, markUpPercentage = 50m, lowStockCount = 0m }))
            .GetProperty("id").GetInt32();
        var now = DateTime.UtcNow;
        var days = new[] { 27, 20, 14, 9, 6, 3, 2, 1, 0 };
        foreach (var (daysAgo, index) in days.Select((d, i) => (d, i)))
        {
            var quantity = 20 + (index * 37 % 90);
            await PostAsync("/api/sales/offline-sync", new
            {
                syncId = Guid.NewGuid(),
                createdAtUtc = now.AddDays(-daysAgo).AddMinutes(-10),
                paymentMethod = "Cash",
                amountReceived = quantity * 100m,
                items = new[] { new { productId, quantity, unitPrice = 100m } }
            });
        }

        await GotoAppAsync("");
        var trend = Page.Locator("[data-widget='DailySalesTrendWidget']");
        await Assertions.Expect(trend.Locator(".trend-col")).ToHaveCountAsync(30, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(trend.Locator(".trend-summary")).ToContainTextAsync("30-day total");

        // Set a daily target from Customize; the trend draws it as a line.
        await Page.Locator("#customizeDashboard").ClickAsync();
        await trend.Locator(".edit-targets").ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await dialog.GetByLabel("Daily sales target").FillAsync("5000");
        await dialog.GetByLabel("Daily sales target").PressAsync("Tab");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

        await Assertions.Expect(trend.Locator(".trend-key")).ToContainTextAsync("Daily target ₱5,000.00", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(trend.Locator(".trend-summary")).ToContainTextAsync("Days on target");

        var shots = Environment.GetEnvironmentVariable("E2E_SHOTS");
        if (!string.IsNullOrEmpty(shots))
        {
            await trend.ScrollIntoViewIfNeededAsync();
            await trend.Locator(".trend-col").Nth(26).HoverAsync();
            await trend.ScreenshotAsync(new() { Path = Path.Combine(shots, "trend-desktop.png") });
            await Page.SetViewportSizeAsync(390, 844);
            await trend.ScrollIntoViewIfNeededAsync();
            await trend.Locator(".trend-col").Nth(28).ClickAsync();
            await trend.ScreenshotAsync(new() { Path = Path.Combine(shots, "trend-phone.png") });
        }
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Dashboard_SalesOverview_StepsBackThroughDays()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        async Task<System.Text.Json.JsonElement> PostAsync(string url, object body) =>
            await Page.EvaluateAsync<System.Text.Json.JsonElement>(
                @"async ([url, body]) => {
                    const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
                    const text = await r.text();
                    if (!r.ok) throw new Error(url + ' ' + r.status + ' ' + text);
                    return text ? JSON.parse(text) : null;
                }", new object[] { url, body });

        var stamp = Guid.NewGuid().ToString("N")[..6];
        var name = $"Day item {stamp}";
        var productId = (await PostAsync("/api/products", new { name, productCode = $"DY-{stamp}", currentCostPrice = 10m, markUpPercentage = 50m, lowStockCount = 0m }))
            .GetProperty("id").GetInt32();
        // A sale two days ago (midday, so it can't slip into another day in the browser's time zone).
        var twoDaysAgoNoon = DateTime.Now.Date.AddDays(-2).AddHours(12).ToUniversalTime();
        await PostAsync("/api/sales/offline-sync", new
        {
            syncId = Guid.NewGuid(),
            createdAtUtc = twoDaysAgoNoon,
            paymentMethod = "Cash",
            amountReceived = 777m,
            items = new[] { new { productId, quantity = 7, unitPrice = 111m } }
        });

        await GotoAppAsync("");
        var overview = Page.Locator("[data-widget='MonthlyTargetWidget']");
        await Assertions.Expect(overview.Locator("#dayDate")).ToHaveTextAsync(DateTime.Now.ToString("dddd, MMMM d, yyyy"), new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(overview.Locator(".day-next")).ToBeDisabledAsync();
        await Assertions.Expect(overview).Not.ToContainTextAsync(name); // no items list at all when today has no sales

        await overview.Locator(".day-prev").ClickAsync();
        await overview.Locator(".day-prev").ClickAsync();
        await Assertions.Expect(overview.Locator("#dayDate")).ToHaveTextAsync(DateTime.Now.AddDays(-2).ToString("dddd, MMMM d, yyyy"));
        var line = overview.Locator("#dayItems li", new() { HasText = name });
        await Assertions.Expect(line).ToContainTextAsync("x 7", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(line).ToContainTextAsync("₱777.00");
        await Assertions.Expect(overview.Locator("#dayProfit")).ToBeVisibleAsync();
        await Assertions.Expect(overview.Locator(".hour-col")).ToHaveCountAsync(24);

        await overview.Locator(".day-today").ClickAsync();
        await Assertions.Expect(overview.Locator("#dayDate")).ToHaveTextAsync(DateTime.Now.ToString("dddd, MMMM d, yyyy"));

        // The period picker sits in the card's title row; Month shows the month as the range.
        await overview.Locator(".widget-card-header .sales-period-select").ClickAsync();
        await Page.Locator(".mud-popover-open .mud-list-item").Filter(new() { HasTextString = "Month" }).First.ClickAsync();
        await Assertions.Expect(overview.Locator("#dayDate")).ToHaveTextAsync(DateTime.Now.ToString("MMMM yyyy"), new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(overview.Locator(".day-nav .mud-select")).ToHaveCountAsync(0);
        await Assertions.Expect(overview.Locator(".day-next")).ToBeDisabledAsync();
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Dashboard_LoyverseSyncWidget_HideThenAddBackFromPreview()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        var widget = Page.Locator("[data-widget='LoyverseSyncWidget']");
        await Assertions.Expect(widget.GetByTestId("loyverse-widget-open")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(widget.GetByTestId("loyverse-widget-status")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("Not connected|Never synced|Last synced"), new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // Hide it, then bring it back through "Add widget", which previews each hidden widget.
        await Page.Locator("#customizeDashboard").ClickAsync();
        await widget.GetByRole(AriaRole.Button, new() { Name = "Hide" }).ClickAsync();
        await Assertions.Expect(widget).ToHaveCountAsync(0);
        await Page.Locator("#addWidget").ClickAsync();

        var dialog = Page.Locator(".mud-dialog");
        var option = dialog.Locator("[data-widget-option='LoyverseSyncWidget']");
        await Assertions.Expect(option).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(option.Locator(".aw-preview")).ToContainTextAsync("Open Loyverse Sync", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        var shots = Environment.GetEnvironmentVariable("E2E_SHOTS");
        if (!string.IsNullOrEmpty(shots))
        {
            await Page.WaitForTimeoutAsync(1500);
            await Page.ScreenshotAsync(new() { Path = Path.Combine(shots, "add-widget-desktop.png") });
        }

        await option.GetByRole(AriaRole.Button, new() { Name = "Add Loyverse sync" }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(widget).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save layout" }).ClickAsync();

        await GotoAppAsync("");
        await Assertions.Expect(widget.GetByTestId("loyverse-widget-open")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

        if (!string.IsNullOrEmpty(shots))
        {
            await Page.SetViewportSizeAsync(390, 844);
            await widget.ScrollIntoViewIfNeededAsync();
            await widget.ScreenshotAsync(new() { Path = Path.Combine(shots, "loyverse-widget-phone.png") });
            await Page.Locator("#customizeDashboard").ClickAsync();
            await Page.Locator("[data-widget='ExpiryAlertsWidget']").GetByRole(AriaRole.Button, new() { Name = "Hide" }).ClickAsync();
            await Page.Locator("#addWidget").ClickAsync();
            await Page.WaitForTimeoutAsync(1500);
            await Page.ScreenshotAsync(new() { Path = Path.Combine(shots, "add-widget-phone.png") });
            await Page.Locator(".mud-dialog").GetByRole(AriaRole.Button, new() { Name = "Close" }).Last.ClickAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        }
        await AssertNoBlazorErrorAsync();
    }

    // Saving used to leave the previous save's rows behind as "hidden", and those could win on the next
    // visit: after a few saves the dashboard came back empty.
    [Fact]
    public async Task Dashboard_Layout_SurvivesSavingMoreThanOnce()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        var stock = Page.Locator("[data-widget='StockWarningWidget']");
        var cards = Page.Locator("[data-widget]");
        await Assertions.Expect(stock).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        var count = await cards.CountAsync();

        async Task SaveAndReopenAsync()
        {
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save layout" }).ClickAsync();
            await Assertions.Expect(Page.Locator("#customizeDashboard")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
            await GotoAppAsync("");
            await Assertions.Expect(Page.Locator("#customizeDashboard")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        }

        for (var round = 0; round < 2; round++)
        {
            await Page.Locator("#customizeDashboard").ClickAsync();
            await stock.GetByRole(AriaRole.Button, new() { Name = "Hide" }).ClickAsync();
            await SaveAndReopenAsync();
            await Assertions.Expect(cards).ToHaveCountAsync(count - 1);
            await Assertions.Expect(stock).ToHaveCountAsync(0);

            await Page.Locator("#customizeDashboard").ClickAsync();
            await Page.Locator("#addWidget").ClickAsync();
            await Page.Locator("[data-widget-option='StockWarningWidget']").GetByRole(AriaRole.Button, new() { Name = "Add Stock watch" }).ClickAsync();
            await Assertions.Expect(stock).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
            await SaveAndReopenAsync();
            await Assertions.Expect(cards).ToHaveCountAsync(count);
            await Assertions.Expect(cards.Last).ToHaveAttributeAsync("data-widget", "StockWarningWidget");
        }
        await AssertNoBlazorErrorAsync();
    }
}
