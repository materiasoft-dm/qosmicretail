using System.Text.Json;
using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Opening a shipment: from the list, also one without a purchase order, from its order and from an item's history.</summary>
public class ShipmentDetailsTests : BlazorTestBase
{
    public ShipmentDetailsTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Content => Page.Locator("article.content");
    private ILocator Header => Page.GetByTestId("shipment-header");
    private ILocator Item(string name) => Page.GetByTestId("shipment-item").Filter(new() { HasTextString = name });

    private Task ExpectAtAsync(string path) => Assertions.Expect(Page).ToHaveURLAsync($"{BaseUrl}/{path}", new() { Timeout = UiTimeoutMs });

    private async Task<int> ReceiveAsync(object items, int? supplierId = null, int? purchaseOrderId = null, string? trackingNumber = null, string? notes = null) =>
        (await ApiPostAsync("/api/shipments", new
        {
            syncId = Guid.NewGuid(), statusId = 2, arrivalDate = "2026-12-15T12:00:00Z", supplierId, purchaseOrderId, trackingNumber, notes, items
        })).GetProperty("id").GetInt32();

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(390, 844)]
    public async Task AShipmentWithoutAnOrder_OpensFromTheList_WithItsItemsAndCosts(int width, int height)
    {
        await Page.SetViewportSizeAsync(width, height);
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var (biogesic, gauze) = (await ApiCreateProductAsync("Biogesic"), await ApiCreateProductAsync("Gauze Pad"));
        var shipment = await ReceiveAsync(new object[]
        {
            new { productId = biogesic, quantity = 100, unitCost = 3.8m, unitSalePrice = 5.5m, batchNumber = "LOT-7", expiryDate = "2030-01-31" },
            new { productId = gauze, quantity = 12.5m, unitCost = 10, unitSalePrice = 18 }
        }, await ApiCreateSupplierAsync("Zuellig"), trackingNumber: "DR-204518", notes: "Box 2 was open");

        await GotoAppAsync("shipments");
        await FirstRow.ClickAsync(); // anywhere on it
        await ExpectAtAsync($"shipments/{shipment}");

        foreach (var text in new[] { "Received", "Zuellig", "Dec 15, 2026", "Main", "Recorded by", "DR-204518", "Box 2 was open" }) await ExpectTextAsync(Header, text);
        await ExpectTextAsync(Page.GetByTestId("shipment-total"), "₱505.00");
        // What is on screen: a phone has no columns, and says it under the name.
        async Task ExpectShownAsync(string item, params string[] texts)
        {
            foreach (var text in texts) await Assertions.Expect(Item(item)).ToContainTextAsync(text, new() { UseInnerText = true });
        }
        await ExpectShownAsync("Biogesic", "100", "₱3.80", "₱5.50", "₱380.00", "Batch LOT-7 · Expires 2030-01-31");
        await ExpectShownAsync("Gauze Pad", "12.5", "₱10.00", "₱18.00", "₱125.00");
        await ExpectCountAsync(Item("Gauze Pad").GetByTestId("shipment-batch"), 0);

        await Page.GetByTestId("back-button").ClickAsync();
        await ExpectAtAsync("shipments");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task AnOrdersShipment_OpensFromTheOrder_AndFromAnItemsHistory()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var supplier = await ApiCreateSupplierAsync("Norvic");
        var product = await ApiCreateProductAsync("Amoxicillin");
        var order = (await ApiPostAsync("/api/purchase-orders", new { supplierId = supplier, lines = new[] { new { productId = product, quantity = 10, estimatedUnitCost = 5 } } }))
            .GetProperty("id").GetInt32();
        await ApiPostAsync($"/api/purchase-orders/{order}/approve", new { });
        var shipment = await ReceiveAsync(new[] { new { productId = product, quantity = 4, unitCost = 5, unitSalePrice = 9 } }, supplier, order);

        // Its number in the list opens the order, not the shipment.
        await GotoAppAsync("shipments");
        await FirstRow.GetByRole(AriaRole.Link, new() { NameRegex = new("^PO-") }).ClickAsync();
        await ExpectAtAsync($"purchase-orders/{order}");
        await Content.GetByRole(AriaRole.Link, new() { Name = "Received 2026-12-15" }).ClickAsync();
        await ExpectAtAsync($"shipments/{shipment}");
        await ExpectTextAsync(Item("Amoxicillin"), "₱20.00");
        await Header.GetByRole(AriaRole.Link, new() { NameRegex = new("^PO-") }).ClickAsync();
        await ExpectAtAsync($"purchase-orders/{order}");

        await GotoInAppAsync($"products/{product}?tab=history");
        await Page.Locator("#historyTimeline").GetByRole(AriaRole.Link, new() { Name = "Received from Norvic" }).ClickAsync();
        await ExpectAtAsync($"shipments/{shipment}");
        await Item("Amoxicillin").GetByRole(AriaRole.Link).ClickAsync();
        await Assertions.Expect(Page).ToHaveURLAsync(new Regex($"/products/{product}$"), new() { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task CostsAreForThoseWhoMaySeeThem_AndOpeningIsAPermissionOfItsOwn()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var shipment = await ReceiveAsync(new[] { new { productId = await ApiCreateProductAsync("Gauze Pad"), quantity = 6, unitCost = 5, unitSalePrice = 9 } });
        var checker = await ApiCreateStaffAsync("Checker", "Shipment List", "Shipment View");
        var clerk = await ApiCreateStaffAsync("Clerk", "Shipment List");

        await Context.ClearCookiesAsync();
        await LoginAsync(checker, StaffPassword);
        await GotoAppAsync("shipments");
        await FirstRow.ClickAsync();
        await ExpectTextAsync(Header, "No supplier");
        await ExpectTextAsync(Item("Gauze Pad"), "6");
        await ExpectCountAsync(Item("Gauze Pad").GetByRole(AriaRole.Link), 0); // may not open products
        Assert.DoesNotContain("₱", await Content.InnerTextAsync());
        var line = (await ApiGetAsync($"/api/shipments/{shipment}")).GetProperty("items")[0];
        foreach (var hidden in new[] { "unitCost", "unitSalePrice" }) Assert.Equal(JsonValueKind.Null, line.GetProperty(hidden).ValueKind);

        await Context.ClearCookiesAsync();
        await LoginAsync(clerk, StaffPassword);
        await GotoAppAsync("shipments");
        await ExpectTextAsync(FirstRow, "Received");
        await ExpectCountAsync(Content.GetByLabel("View"), 0);
        await FirstRow.ClickAsync();
        await Page.WaitForTimeoutAsync(300);
        await ExpectAtAsync("shipments");
        await GotoInAppAsync($"shipments/{shipment}");
        await ExpectTextAsync(Content, "have access");
        Assert.Equal(403, (await Page.APIRequest.GetAsync($"/api/shipments/{shipment}")).Status);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task AShipmentOpenedBefore_OpensWithoutAConnection_AndAnotherSaysItNeedsOne()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var items = new[] { new { productId = await ApiCreateProductAsync("Gauze Pad"), quantity = 6, unitCost = 5, unitSalePrice = 9 } };
        var opened = await ReceiveAsync(items, trackingNumber: "DR-opened");
        await ReceiveAsync(items, trackingNumber: "DR-other");

        await GotoAppAsync("shipments");
        await Page.WaitForFunctionAsync("() => navigator.serviceWorker && navigator.serviceWorker.controller !== null", null, new() { Timeout = 60000 });
        // A reload under the service worker's control, so that it saves what is opened from here on.
        await Page.ReloadAsync();
        await WaitForInteractiveAsync();
        await Row("DR-opened").ClickAsync();
        await ExpectTextAsync(Item("Gauze Pad"), "₱30.00");
        await WaitUntilAsync($"async () => !!(await (await caches.open('mercurius-data')).match(location.origin + '/api/shipments/{opened}'))");
        await GotoInAppAsync("shipments");
        await ExpectVisibleAsync(Row("DR-opened"));

        await Context.SetOfflineAsync(true);
        await Row("DR-opened").ClickAsync();
        await ExpectTextAsync(Item("Gauze Pad"), "₱30.00");
        await GotoInAppAsync("shipments");
        await Row("DR-other").ClickAsync();
        await ExpectTextAsync(Page.GetByTestId("shipment-load-error"), "Without a connection, only the ones you opened before are here.");

        await Context.SetOfflineAsync(false);
        await Button("Try again").ClickAsync();
        await ExpectTextAsync(Header, "DR-other");
        await AssertNoBlazorErrorAsync();
    }
}
