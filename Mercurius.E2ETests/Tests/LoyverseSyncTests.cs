using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

/// <summary>
/// Settings, Loyverse sync: save a token, run the sync against a fake Loyverse (FakeLoyverseServer),
/// and check what lands in Mercurius: products with category/price/barcode, stock set through an
/// adjustment, old sales as history that don't touch stock, running it again doesn't double anything, and a
/// later sale takes its own units out of stock while only a delivery shows up as an adjustment. After the first one it also runs by itself.
/// Each test ends by taking the token out, so no later test finds a sync running by itself.
/// </summary>
public class LoyverseSyncTests : BlazorTestBase
{
    public LoyverseSyncTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private async Task<List<JsonElement>> LoyProductsAsync()
    {
        var response = await Context.APIRequest.GetAsync("/api/products?search=Loy&pageSize=50");
        var json = (await response.JsonAsync())!.Value;
        return json.GetProperty("items").EnumerateArray().ToList();
    }

    private async Task RunSyncAsync()
    {
        await Page.GetByTestId("loyverse-sync").ClickAsync();
        await Assertions.Expect(Page.GetByTestId("loyverse-status")).ToContainTextAsync("Sync finished",
            new LocatorAssertionsToContainTextOptions { Timeout = 60000 });
    }

    // A MudTextField puts extra attributes on the input itself or on its wrapper.
    private ILocator TokenField => Page.Locator("[data-testid='loyverse-token'] input, input[data-testid='loyverse-token']").First;

    private ILocator Counter(string caption) =>
        Page.GetByTestId("loyverse-status").Locator("div").Filter(new LocatorFilterOptions { HasTextString = caption }).Last;

    [Fact]
    public async Task Sync_ImportsProductsStockAndSales_AndRunningItAgainDoesNotDoubleThem()
    {
        Fixture.Server.FakeLoyverse.Reset();
        await LoginAsAdminAsync();
        await GotoAppAsync("loyverse-sync");

        // A wrong token is saved but refused when connecting (the fake answers 401).
        await TokenField.FillAsync("not-the-right-token");
        await Page.GetByTestId("loyverse-save").ClickAsync();
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("did not accept the access token",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // Replacing it with the right one connects.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Replace token" }).ClickAsync();
        await TokenField.FillAsync(FakeLoyverseServer.Token);
        await Page.GetByTestId("loyverse-save").ClickAsync();
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("E2E Pharmacy",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // Added here without an SKU before Loyverse had it: the sync links it to the Loyverse item instead of adding a second one.
        var added = await Context.APIRequest.PostAsync("/api/purchase-orders/new-item", new APIRequestContextOptions { DataObject = new { name = "loy cough  syrup 60ml (tussol)" } });
        Assert.True(added.Ok, await added.TextAsync());
        var addedId = (await added.JsonAsync())!.Value.GetProperty("id").GetInt32();
        var leftover = await Context.APIRequest.PostAsync("/api/purchase-orders/new-item", new APIRequestContextOptions { DataObject = new { name = "Unheard-of Balm" } });
        Assert.True(leftover.Ok, await leftover.TextAsync());

        await RunSyncAsync();
        await Assertions.Expect(Counter("Products added")).ToContainTextAsync("2");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("now linked instead of added twice: Loy Cough Syrup 60ml (TUSSOL)");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("no match in Loyverse: ");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("Unheard-of Balm");
        await Assertions.Expect(Counter("Sales imported")).ToContainTextAsync("2");

        var products = await LoyProductsAsync();
        var aspirin = products.Single(p => p.GetProperty("name").GetString() == "Loy Aspirin 500mg");
        Assert.Equal("Loy Pain Relief", aspirin.GetProperty("category").GetString());
        Assert.Equal(5m, aspirin.GetProperty("salePrice").GetDecimal());
        Assert.Equal(2.5m, aspirin.GetProperty("costPrice").GetDecimal());
        Assert.Equal("4800001", aspirin.GetProperty("barcode").GetString());
        // Loyverse says 40 in stock; the two imported sales are history and must not take any off.
        Assert.Equal(40m, aspirin.GetProperty("stock").GetDecimal());
        // Stock isn't tracked in Loyverse for the cough syrup, so it isn't invented here either.
        var cough = products.Single(p => p.GetProperty("name").GetString() == "Loy Cough Syrup 60ml (TUSSOL)");
        Assert.Equal(0m, cough.GetProperty("stock").GetDecimal());
        Assert.Equal(addedId, cough.GetProperty("id").GetInt32());
        Assert.Equal("LOY-COUGH", cough.GetProperty("productCode").GetString());
        async Task<(string?, string?)> CoughNamesAsync()
        {
            var item = await ApiGetAsync($"/api/products/{addedId}");
            return (item.GetProperty("genericName").GetString(), item.GetProperty("brandName").GetString());
        }
        // In a category of generics, the name's two parts are saved apart as well.
        Assert.Equal(("Loy Cough Syrup 60ml", "TUSSOL"), await CoughNamesAsync());
        // The item deleted in Loyverse comes over as an inactive product.
        var old = products.Single(p => p.GetProperty("name").GetString() == "Loy Old Item");
        Assert.False(old.GetProperty("isActive").GetBoolean());

        // The opening stock is explained by an adjustment.
        await GotoAppAsync("adjustments");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("Migration from Loyverse",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // On a phone each adjustment is one card (product, +/- quantity, reason chip) instead of stacked table rows.
        await Page.SetViewportSizeAsync(390, 844);
        var card = Page.GetByTestId("adjustment-card").Filter(new() { HasText = "Loy Aspirin 500mg" });
        await Assertions.Expect(card).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(card.Locator(".adj-card-qty")).ToHaveTextAsync("+40");
        await Assertions.Expect(card.Locator(".adj-chip-loyverse")).ToContainTextAsync("Migration from Loyverse");
        await Assertions.Expect(Page.Locator("td.adj-col").First).ToBeHiddenAsync();
        await Page.SetViewportSizeAsync(1280, 720);

        // The sales are on the Invoices list (opened on their dates; it shows today by default),
        // with the discounted line at what the customer paid.
        await GotoAppAsync("invoices?from=2026-11-25&to=2026-12-05");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("LV-9-1002",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // The imported lines are visible to the app (not just stored): the invoice shows what was sold.
        var list = (await (await Context.APIRequest.GetAsync("/api/invoice-list?search=LV-9-1002")).JsonAsync())!.Value;
        var invoiceId = list.GetProperty("items").EnumerateArray().First().GetProperty("id").GetInt32();
        var detail = (await (await Context.APIRequest.GetAsync($"/api/invoice-list/{invoiceId}")).JsonAsync())!.Value;
        Assert.Contains("Loy Cough Syrup 60ml (TUSSOL)", detail.GetRawText());

        // The invoice page shows the discounted total against the list price, and where it came from.
        await GotoAppAsync($"invoices/{invoiceId}");
        await Assertions.Expect(Page.GetByTestId("invoice-total")).ToContainTextAsync("58.50",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        var summary = Page.GetByTestId("invoice-summary");
        await Assertions.Expect(summary).ToContainTextAsync("Subtotal₱65.00");
        await Assertions.Expect(summary).ToContainTextAsync("Discount−₱6.50");
        await Assertions.Expect(summary).ToContainTextAsync("GCASH");
        await Assertions.Expect(Page.GetByTestId("invoice-header")).ToContainTextAsync("Loyverse");

        // Running it again changes nothing twice, and keeps a barcode that was scanned here for an item without one in Loyverse.
        await ApiPutAsync($"/api/products/{addedId}/barcode", new { barcode = "4800002" });
        await ApiPutAsync($"/api/products/{addedId}/details", new { details = new { name = "Loy Cough Syrup 60ml (TUSSOL)", genericName = "Cough mixture 60ml", barcode = "4800002", productCategoryId = (await ApiGetAsync($"/api/products/{addedId}")).GetProperty("productCategoryId").GetInt32() } });
        await GotoAppAsync("loyverse-sync");
        await RunSyncAsync();
        await Assertions.Expect(Counter("Products added")).ToContainTextAsync("0");
        await Assertions.Expect(Counter("Products updated")).ToContainTextAsync("0");
        Assert.Equal("4800002", (await ApiGetAsync($"/api/products/{addedId}")).GetProperty("barcode").GetString());
        Assert.Equal(("Cough mixture 60ml", "TUSSOL"), await CoughNamesAsync()); // typed here, so the sync leaves it
        await Assertions.Expect(Counter("Sales imported")).ToContainTextAsync("0");
        await Assertions.Expect(Counter("Sales already there")).ToContainTextAsync("2");
        Assert.Equal(40m, AspirinStock(await LoyProductsAsync()));
        await Assertions.Expect(Counter("Stock adjustments")).ToContainTextAsync("0");

        // Later in Loyverse: 3 sold, then 10 delivered (40 - 3 + 10 = 47).
        Fixture.Server.FakeLoyverse.SellAspirinNow("9-1003", 3);
        Fixture.Server.FakeLoyverse.ReceiveAspirin(10);

        // While it runs, the page says what it is doing right now (slow the fake down to see it).
        Fixture.Server.FakeLoyverse.ResponseDelayMs = 700;
        try
        {
            await Page.GetByTestId("loyverse-sync").ClickAsync();
            var now = Page.GetByTestId("loyverse-now");
            await Assertions.Expect(now).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
            await Assertions.Expect(now).ToContainTextAsync("Fetching", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
            await Assertions.Expect(Page.GetByTestId("loyverse-transfer")).ToBeVisibleAsync();
            await Assertions.Expect(Page.GetByTestId("loyverse-elapsed")).ToContainTextAsync("Running for");
            await Assertions.Expect(Page.GetByTestId("loyverse-log")).ToContainTextAsync("Connected to E2E Pharmacy");
        }
        finally
        {
            Fixture.Server.FakeLoyverse.ResponseDelayMs = 0;
        }

        // The new sale takes its 3 out of stock as a sale; only the delivery is an adjustment (+10),
        // under the ongoing reason, not "Migration", and no decrease is recorded for the sale.
        await Assertions.Expect(Page.GetByTestId("loyverse-status")).ToContainTextAsync("Sync finished",
            new LocatorAssertionsToContainTextOptions { Timeout = 60000 });
        await Assertions.Expect(Page.GetByTestId("loyverse-log")).ToContainTextAsync("Finished:");
        await Assertions.Expect(Counter("Sales imported")).ToContainTextAsync("1");
        await Assertions.Expect(Counter("Units sold from stock")).ToContainTextAsync("3");
        await Assertions.Expect(Counter("Stock adjustments")).ToContainTextAsync("1");
        Assert.Equal(47m, AspirinStock(await LoyProductsAsync()));

        await GotoAppAsync("adjustments");
        var adjustments = Page.Locator("article.content");
        await Assertions.Expect(adjustments).ToContainTextAsync("Loyverse stock sync",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(adjustments).Not.ToContainTextAsync("Loyverse stock sync (decrease)");
        await Assertions.Expect(adjustments).Not.ToContainTextAsync("Migration from Loyverse (decrease)");

        // The note says when Loyverse's count changed, what most likely changed it, and who ran the sync;
        // opening the adjustment shows all of it.
        await Page.GetByText("Loyverse stock sync").First.ClickAsync();
        var details = Page.GetByTestId("adjustment-details");
        await Assertions.Expect(details).ToContainTextAsync("+10", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(details).ToContainTextAsync($"Loyverse's count changed {DateTime.Now.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}");
        await Assertions.Expect(details).ToContainTextAsync("not by a sale or refund");
        await Assertions.Expect(details).ToContainTextAsync("inventory change in Loyverse");
        await Assertions.Expect(details).ToContainTextAsync("Synced by");
        await Assertions.Expect(details).ToContainTextAsync("ran the Loyverse sync");
        await AssertNoBlazorErrorAsync();

        // ---- Refunds and cancellations. Loyverse (stock 47): 2 of sale 9-1003 refunded (+2), 1 of the old
        // history sale 9-1001 refunded (+1), a sale 9-1006 of 4 rung up and cancelled (net 0), and the
        // discounted cough syrup sale 9-1002 cancelled (stock not tracked). Loyverse now has 50.
        var fake = Fixture.Server.FakeLoyverse;
        fake.RefundAspirinNow("9-1004", "9-1003", 2);
        fake.RefundAspirinNow("9-1005", "9-1001", 1);
        fake.SellAspirinNow("9-1006", 4);
        fake.CancelReceipt("9-1006");
        fake.CancelReceipt("9-1002");

        await GotoAppAsync("loyverse-sync");
        await RunSyncAsync();
        await Assertions.Expect(Counter("Sales imported")).ToContainTextAsync("0");
        await Assertions.Expect(Counter("Refunds imported")).ToContainTextAsync("2");
        await Assertions.Expect(Counter("Units refunded to stock")).ToContainTextAsync("3");
        await Assertions.Expect(Counter("Cancellations reversed")).ToContainTextAsync("1");
        // The refunds explain every unit: nothing is left over for a stock-sync adjustment.
        await Assertions.Expect(Counter("Stock adjustments")).ToContainTextAsync("0");
        await Assertions.Expect(Page.GetByTestId("loyverse-log")).ToContainTextAsync("Refunds saved: 2 new");
        Assert.Equal(50m, AspirinStock(await LoyProductsAsync()));

        // The refunds are on the Refunds page, against their sales; the cancelled sale isn't a sale any more,
        // and the sale cancelled before it was ever imported never shows up.
        await GotoAppAsync("refunds");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("LV-9-1004",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("LV-9-1005");
        Assert.Equal("Deleted", await InvoiceStatusAsync("LV-9-1002"));
        Assert.Equal("Completed", await InvoiceStatusAsync("LV-9-1003"));
        Assert.Null(await InvoiceStatusAsync("LV-9-1006"));

        // Running it again changes nothing.
        await GotoAppAsync("loyverse-sync");
        await RunSyncAsync();
        await Assertions.Expect(Counter("Refunds imported")).ToContainTextAsync("0");
        await Assertions.Expect(Counter("Refunds already there")).ToContainTextAsync("2");
        await Assertions.Expect(Counter("Cancellations reversed")).ToContainTextAsync("0");
        await Assertions.Expect(Counter("Stock adjustments")).ToContainTextAsync("0");
        Assert.Equal(50m, AspirinStock(await LoyProductsAsync()));

        // The refund 9-1004 is cancelled (-2), then its sale 9-1003 (+3): Loyverse has 51. Both are undone
        // here, the stock follows, and still no stock-sync adjustment is needed.
        fake.CancelReceipt("9-1004");
        fake.CancelReceipt("9-1003");
        await RunSyncAsync();
        await Assertions.Expect(Counter("Cancellations reversed")).ToContainTextAsync("2");
        await Assertions.Expect(Counter("Stock adjustments")).ToContainTextAsync("0");
        Assert.Equal(51m, AspirinStock(await LoyProductsAsync()));
        Assert.Equal("Deleted", await InvoiceStatusAsync("LV-9-1003"));
        await GotoAppAsync("refunds");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("LV-9-1005",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("article.content")).Not.ToContainTextAsync("LV-9-1004");

        await GotoAppAsync("adjustments");
        adjustments = Page.Locator("article.content");
        await Assertions.Expect(adjustments).ToContainTextAsync("Loyverse sale cancelled",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(adjustments).ToContainTextAsync("Loyverse refund cancelled");
        await Assertions.Expect(adjustments).Not.ToContainTextAsync("Loyverse stock sync (decrease)");

        // GCash: the balance is entered, then receipts with cash-ins, cash-outs and GCash payments come in through
        // "Get latest" on the GCash page. The items are recognised by name, and only their fees are sales.
        async Task<JsonElement> JsonAsync(string url) => (await (await Context.APIRequest.GetAsync(url)).JsonAsync())!.Value;
        var entry = await Context.APIRequest.PostAsync("/api/gcash/entries", new APIRequestContextOptions
            { DataObject = new { syncId = Guid.NewGuid(), kind = "Check", amount = 2000 } });
        Assert.True(entry.Ok, await entry.TextAsync());
        var before = await JsonAsync("/api/gcash?utcOffsetMinutes=0");
        var salesBefore = (await JsonAsync("/api/dashboard/day?utcOffsetMinutes=0")).GetProperty("day").GetProperty("netSales").GetDecimal();
        fake.UseGCash();
        await GotoAppAsync("gcash");
        await Page.GetByTestId("gcash-loyverse").GetByRole(AriaRole.Button).ClickAsync();
        await Assertions.Expect(Page.GetByTestId("gcash-balance")).ToHaveTextAsync("₱1,565.00", // 2,000 + 50 - 1,000 + 515
            new LocatorAssertionsToHaveTextOptions { Timeout = 60000 });
        var after = await JsonAsync("/api/gcash?utcOffsetMinutes=0");
        Assert.Equal(8.5m + 1015 - 500, after.GetProperty("drawerTotal").GetDecimal() - before.GetProperty("drawerTotal").GetDecimal());
        Assert.Equal(30m, after.GetProperty("fees").GetDecimal() - before.GetProperty("fees").GetDecimal());
        Assert.Equal(salesBefore + 58.5m + 30, (await JsonAsync("/api/dashboard/day?utcOffsetMinutes=0")).GetProperty("day").GetProperty("netSales").GetDecimal());
        await DisconnectAsync();
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>After the first sync, sales and price changes come over by themselves; each time only what changed is asked for, and only what differs is saved.</summary>
    [Fact]
    public async Task Sync_RunsByItself_AndTakesOnlyWhatChanged()
    {
        var loyverse = Fixture.Server.FakeLoyverse;
        loyverse.Reset();
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiPutAsync("/api/admin/loyverse/token", new { token = FakeLoyverseServer.Token });

        // On from the start, but the first one is for the owner to see.
        await GotoAppAsync("loyverse-sync");
        await ExpectTextAsync(Page.GetByTestId("loyverse-auto"), "Every 15 minutes");
        await ExpectTextAsync(Page.GetByTestId("loyverse-next"), "Starts after the first sync");
        await RunSyncAsync();
        await ExpectTextAsync(Page.GetByTestId("loyverse-next"), "Next sync: ");

        loyverse.SellAspirinNow("9-3001", 2);
        loyverse.SetAspirinPrice(6);
        loyverse.TakeRequests();
        // Switched off and on again it doesn't wait its 15 minutes.
        await SelectOptionAsync("How often", "Only when I press Sync now");
        await ExpectCountAsync(Page.GetByTestId("loyverse-next"), 0);
        await SelectOptionAsync("How often", "Every 5 minutes");
        await ExpectResultAsync("1 new sale, 1 product updated");
        var asked = loyverse.TakeRequests();
        Assert.Contains(asked, r => r.StartsWith("receipts"));
        Assert.All(asked.Where(r => r.StartsWith("receipts") || r.StartsWith("items") || r.StartsWith("inventory")), r => Assert.Matches("updated_at_min=|variant_ids=", r));

        var aspirin = (await LoyProductsAsync()).Single(p => p.GetProperty("name").GetString() == "Loy Aspirin 500mg");
        Assert.Equal((6m, 38m), (aspirin.GetProperty("salePrice").GetDecimal(), aspirin.GetProperty("stock").GetDecimal()));
        Assert.Equal("Completed", await InvoiceStatusAsync("LV-9-3001"));

        // An open dashboard takes in what a sync brings.
        await GotoInAppAsync("");
        await ExpectTextAsync(Page.Locator("#dayNetSales"), "₱10.00");
        loyverse.SellAspirinNow("9-3002", 3);
        await SyncByItselfAsync("1 new sale");
        await Page.Locator("#bell").ClickAsync(); // it looks when the bell is opened, else every two minutes
        await ExpectTextAsync(Page.Locator("#dayNetSales"), "₱28.00");
        Assert.Equal(35m, AspirinStock(await LoyProductsAsync()));

        // Emptied in Loyverse without a sale: the low stock list says since when.
        var emptied = DateTime.UtcNow.AddSeconds(-1);
        loyverse.ReceiveAspirin(-35);
        await SyncByItselfAsync("1 stock count corrected");
        var soldOut = (await ApiGetAsync("/api/purchase-orders/low-stock")).EnumerateArray().Single(i => i.GetProperty("productName").GetString() == "Loy Aspirin 500mg");
        Assert.Equal(0m, soldOut.GetProperty("stock").GetDecimal());
        Assert.InRange(soldOut.GetProperty("soldOutUtc").GetDateTime(), emptied, DateTime.UtcNow);

        // Asked again for the last ten minutes, to be sure, it gets the same again and saves none of it.
        async Task<int> ChangesAsync() => (await ApiGetAsync("/api/audit-trail?entityType=Product")).GetProperty("total").GetInt32();
        var changes = await ChangesAsync();
        await SyncByItselfAsync("nothing new");
        Assert.Equal(changes, await ChangesAsync());

        // When Loyverse no longer lets it in, it says so where the owner looks.
        loyverse.RefusesToken = true;
        await ApiPutAsync("/api/admin/loyverse/auto-sync", new { minutes = (int?)null });
        await ApiPutAsync("/api/admin/loyverse/auto-sync", new { minutes = 5 });
        await UntilAsync(s => s.GetProperty("lastError").ValueKind == JsonValueKind.String);
        await GotoAppAsync("");
        await ExpectTextAsync(Page.GetByTestId("loyverse-widget-error"), "Loyverse did not accept the access token");
        await GotoInAppAsync("loyverse-sync");
        await ExpectTextAsync(Page.Locator("article.content"), "Loyverse did not accept the access token");
        await DisconnectAsync();
        await ExpectCountAsync(Page.GetByTestId("loyverse-auto"), 0);
        await AssertNoBlazorErrorAsync();
    }

    // On the open page, which looks every ten seconds whether one ran by itself.
    private Task ExpectResultAsync(string result) => Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync($"({result})",
        new LocatorAssertionsToContainTextOptions { Timeout = 60000 });

    private async Task SyncByItselfAsync(string result)
    {
        var before = (await ApiGetAsync("/api/admin/loyverse/settings")).GetProperty("lastSyncUtc").GetDateTime();
        await ApiPutAsync("/api/admin/loyverse/auto-sync", new { minutes = (int?)null });
        await ApiPutAsync("/api/admin/loyverse/auto-sync", new { minutes = 5 });
        var after = await UntilAsync(s => s.GetProperty("lastSyncUtc").GetDateTime() > before);
        Assert.Equal(result, after.GetProperty("lastSyncSummary").GetString());
    }

    private async Task<JsonElement> UntilAsync(Func<JsonElement, bool> isSo)
    {
        for (var i = 0; i < 60; i++)
        {
            var settings = await ApiGetAsync("/api/admin/loyverse/settings");
            if (isSo(settings)) return settings;
            await Task.Delay(500);
        }
        throw new TimeoutException("The sync didn't run by itself within 30 seconds.");
    }

    private async Task DisconnectAsync()
    {
        await GotoAppAsync("loyverse-sync");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Remove", Exact = true }).ClickAsync();
        await ExpectVisibleAsync(TokenField);
    }

    private async Task<string?> InvoiceStatusAsync(string invoiceNumber)
    {
        var list = (await (await Context.APIRequest.GetAsync($"/api/invoice-list?search={invoiceNumber}")).JsonAsync())!.Value;
        var row = list.GetProperty("items").EnumerateArray().FirstOrDefault(i => i.GetProperty("invoiceNumber").GetString() == invoiceNumber);
        return row.ValueKind == JsonValueKind.Undefined ? null : row.GetProperty("statusName").GetString();
    }

    private static decimal AspirinStock(List<JsonElement> products) =>
        products.Single(p => p.GetProperty("name").GetString() == "Loy Aspirin 500mg").GetProperty("stock").GetDecimal();
}
