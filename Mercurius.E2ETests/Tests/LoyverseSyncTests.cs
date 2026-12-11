using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

/// <summary>
/// Settings, Loyverse sync: save a token, run the sync against a fake Loyverse (FakeLoyverseServer),
/// and check what lands in Mercurius: products with category/price/barcode, stock set through an
/// adjustment, old sales as history that don't touch stock, running it again doesn't double anything, and a
/// later sale takes its own units out of stock while only a delivery shows up as an adjustment.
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

        await RunSyncAsync();
        await Assertions.Expect(Counter("Products added")).ToContainTextAsync("3");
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
        var cough = products.Single(p => p.GetProperty("name").GetString() == "Loy Cough Syrup");
        Assert.Equal(0m, cough.GetProperty("stock").GetDecimal());
        // The item deleted in Loyverse comes over as an inactive product.
        var old = products.Single(p => p.GetProperty("name").GetString() == "Loy Old Item");
        Assert.False(old.GetProperty("isActive").GetBoolean());

        // The opening stock is explained by an adjustment.
        await GotoAppAsync("adjustments");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("Migration from Loyverse",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // The sales are on the Invoices list, with the discounted line at what the customer paid.
        await GotoAppAsync("invoices");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("LV-9-1002",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // The imported lines are visible to the app (not just stored): the invoice shows what was sold.
        var list = (await (await Context.APIRequest.GetAsync("/api/invoice-list?search=LV-9-1002")).JsonAsync())!.Value;
        var invoiceId = list.GetProperty("items").EnumerateArray().First().GetProperty("id").GetInt32();
        var detail = (await (await Context.APIRequest.GetAsync($"/api/invoice-list/{invoiceId}")).JsonAsync())!.Value;
        Assert.Contains("Loy Cough Syrup", detail.GetRawText());

        // The invoice page shows the discounted total against the list price, and where it came from.
        await GotoAppAsync($"invoices/{invoiceId}");
        await Assertions.Expect(Page.GetByTestId("invoice-total")).ToContainTextAsync("58.50",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        var summary = Page.GetByTestId("invoice-summary");
        await Assertions.Expect(summary).ToContainTextAsync("Subtotal₱65.00");
        await Assertions.Expect(summary).ToContainTextAsync("Discount−₱6.50");
        await Assertions.Expect(summary).ToContainTextAsync("GCASH");
        await Assertions.Expect(Page.GetByTestId("invoice-header")).ToContainTextAsync("Loyverse");

        // Running it again changes nothing twice.
        await GotoAppAsync("loyverse-sync");
        await RunSyncAsync();
        await Assertions.Expect(Counter("Products added")).ToContainTextAsync("0");
        await Assertions.Expect(Counter("Products updated")).ToContainTextAsync("3");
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
            await Assertions.Expect(now).ToContainTextAsync("Downloading", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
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
        await AssertNoBlazorErrorAsync();
    }

    private static decimal AspirinStock(List<JsonElement> products) =>
        products.Single(p => p.GetProperty("name").GetString() == "Loy Aspirin 500mg").GetProperty("stock").GetDecimal();
}
