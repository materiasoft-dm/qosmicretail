using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Shipments, Stock added in Loyverse: a delivery that staff typed in there becomes a purchase order with its shipment, on a phone as the owner does it.</summary>
public class AddedStockTests : BlazorTestBase
{
    public AddedStockTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Content => Page.Locator("article.content");
    private ILocator Cards => Page.GetByTestId("added-stock");
    private ILocator Card(string supplier, string day) => Cards.Filter(new() { HasTextString = supplier }).Filter(new() { HasTextString = day });
    private ILocator Line(string sku) => Page.Locator($"li[data-product='{sku}']");
    private ILocator Around => Page.GetByTestId("around").Locator("li");
    private static Task OpenAsync(ILocator card) => card.GetByRole(AriaRole.Button).First.ClickAsync();
    private Task ShowAsync(string list) => Content.Locator(".mud-chip").GetByText(list, new() { Exact = true }).ClickAsync();

    private async Task SyncAsync()
    {
        await ApiPostAsync("/api/admin/loyverse/sync", new { });
        for (var i = 0; i < 240; i++)
        {
            var status = (await ApiGetAsync("/api/admin/loyverse/status")).GetProperty("status").GetString();
            if (status == "Completed") return;
            Assert.NotEqual("Failed", status);
            await Task.Delay(250);
        }
        throw new TimeoutException("The sync didn't finish within a minute.");
    }

    private async Task<decimal> StockAsync(string sku) =>
        (await ApiGetAsync($"/api/products?search={sku}")).GetProperty("items").EnumerateArray().Single().GetProperty("stock").GetDecimal();

    private async Task<List<JsonElement>> ShipmentsAsync() => (await ApiGetAsync("/api/shipments")).GetProperty("items").EnumerateArray().ToList();

    [Fact]
    public async Task ADeliveryTypedIntoLoyverse_IsSavedAsAnOrderWithItsShipment_AndCanBeTakenBack()
    {
        var loyverse = Fixture.Server.FakeLoyverse;
        loyverse.Reset();
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var supplier = await ApiCreateSupplierAsync("Zuellig");
        await ApiPutAsync("/api/admin/loyverse/token", new { token = FakeLoyverseServer.Token });
        await SyncAsync();
        // The opening stock was on the shelf already.
        Assert.Equal(0, (await ApiGetAsync("/api/added-stock/summary")).GetProperty("toCheck").GetInt32());
        var category = (await ApiGetAsync("/api/product-categories")).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Loy Pain Relief");
        await ApiPutAsync($"/api/product-categories/{category.GetProperty("id").GetInt32()}", new { name = "Loy Pain Relief", supplierId = supplier, isActive = true });
        loyverse.ReceiveAspirin(10);
        await SyncAsync();
        // What is typed in twice is one line of the order.
        loyverse.ReceiveAspirin(2);
        await SyncAsync();
        Assert.Equal(52m, await StockAsync("LOY-ASP"));

        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync("shipments");
        await ExpectTextAsync(Page.Locator("#addedStock"), "2 to check");
        await Button("Receive Shipment").ClickAsync();
        await ExpectTextAsync(Content, "the next sync takes off again what you receive here");
        await Page.Locator("#addedStock").ClickAsync();
        await ExpectCountAsync(Cards, 1);
        await ExpectTextAsync(Cards, "Zuellig");
        await ExpectTextAsync(Cards, "₱30.00"); // 12 at today's cost of 2.50
        await OpenAsync(Cards);
        await ExpectCountAsync(Line("LOY-ASP"), 2);
        await Assertions.Expect(Line("LOY-ASP").First.GetByLabel("Unit cost")).ToHaveValueAsync("2.50");
        await FillFieldAsync(Line("LOY-ASP").First.GetByLabel("Quantity"), "11");
        await FillFieldAsync(Line("LOY-ASP").Last.GetByLabel("Quantity"), "2");
        await ExpectTextAsync(Page.Locator(".asd-total"), "₱32.50");
        await FillFieldAsync("Receipt number (optional)", "1165530");
        await Button("Save delivery (2)").ClickAsync();
        await ExpectTextAsync(Content, "Nothing to check");

        await ButtonIn(Page.Locator(".mud-snackbar"), "Open").ClickAsync();
        await Assertions.Expect(Page).ToHaveURLAsync(new Regex(@"/purchase-orders/\d+$"), new() { Timeout = UiTimeoutMs });
        await ExpectTextAsync(Content.Locator(".mud-chip").First, "Received");
        await ExpectTextAsync(Content, "Loy Aspirin 500mg");
        await ExpectTextAsync(Content, "₱32.50");
        var order = Page.Url[(Page.Url.LastIndexOf('/') + 1)..];
        var shipment = Assert.Single(await ShipmentsAsync());
        Assert.Equal(("Zuellig", "1165530", 13m), (shipment.GetProperty("supplierName").GetString(), shipment.GetProperty("trackingNumber").GetString(), shipment.GetProperty("unitsReceived").GetDecimal()));

        // The stock is still Loyverse's, and the next sync finds nothing to correct.
        await SyncAsync();
        Assert.Equal(52m, await StockAsync("LOY-ASP"));
        Assert.Equal(0, (await ApiGetAsync("/api/added-stock/summary")).GetProperty("toCheck").GetInt32());

        await Button("Take back").ClickAsync();
        await ButtonIn(Dialog, "Take back").ClickAsync();
        await ExpectCountAsync(Cards, 1);
        Assert.Empty(await ShipmentsAsync());
        Assert.Equal(404, (await Page.APIRequest.GetAsync($"/api/purchase-orders/{order}")).Status);
        Assert.Equal(52m, await StockAsync("LOY-ASP"));

        Assert.True((await Page.APIRequest.DeleteAsync("/api/admin/loyverse/token")).Ok);
        await AssertNoBlazorErrorAsync();
    }

    private int _reason;

    // An item and what was added of it, written as the sync does. Returns the item's id.
    private async Task<int> AddAsync(string name, int? supplierId, decimal quantity, DateTime at)
    {
        if (_reason == 0) _reason = (await ApiPostAsync("/api/adjustment-reasons", new { name = "Loyverse stock sync", isInbound = true })).GetProperty("id").GetInt32();
        var product = await ApiPostAsync("/api/products", new { name, productCode = $"SKU-{name}", supplierId, currentCostPrice = 4, markUpPercentage = 25, currentSalePrice = 5, lowStockCount = 0 });
        var productId = product.GetProperty("id").GetInt32();
        await ApiPostAsync("/api/adjustments", new
        {
            productId, reasonId = _reason, quantity,
            note = $"Stock was 0. Loyverse's count changed {at.ToString("d MMM yyyy h:mm tt", CultureInfo.InvariantCulture)}, not by a sale or refund."
        });
        return productId;
    }

    [Fact]
    public async Task OtherItemsCanBeAddedToADelivery_AndWhatWasNoneIsSetAside()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var (norvic, rk) = (await ApiCreateSupplierAsync("Norvic"), await ApiCreateSupplierAsync("RK Pharma"));
        var day = DateTime.Today.AddDays(-6);
        await AddAsync("Biogesic", norvic, 600, day.AddHours(10));
        await AddAsync("Neozep", norvic, 100, day.AddDays(1).AddHours(9));
        await AddAsync("Amlodipine", rk, 30, day.AddHours(11));
        await AddAsync("Bioflu", norvic, 50, day.AddDays(-9));
        await AddAsync("Bandage", null, 7, day.AddHours(12));

        await Page.SetViewportSizeAsync(390, 844);
        string Day(DateTime at) => at.ToString("ddd, MMM d", CultureInfo.InvariantCulture);
        await GotoAppAsync("shipments/added-stock");
        await ExpectCountAsync(Cards, 5);
        await ExpectTextAsync(Card("No usual supplier", Day(day)), "₱28.00");
        await OpenAsync(Card("Norvic", Day(day)));
        await ExpectCountAsync(Line("SKU-Biogesic"), 1);
        await Page.GetByTestId("show-around").ClickAsync();
        await ExpectCountAsync(Around, 3); // not the one of nine days before
        await Around.Filter(new() { HasTextString = "Neozep" }).GetByRole(AriaRole.Checkbox).ClickAsync();
        await ExpectTextAsync(Page.Locator(".asd-total"), "₱2,800.00");
        await Button("Save delivery (2)").ClickAsync();
        await ExpectCountAsync(Cards, 3);
        await ExpectCountAsync(Line("SKU-Neozep"), 0);
        var shipment = Assert.Single(await ShipmentsAsync());
        Assert.Equal(("Norvic", 700m), (shipment.GetProperty("supplierName").GetString(), shipment.GetProperty("unitsReceived").GetDecimal()));

        // A recount: it leaves the list, and can be put back.
        await OpenAsync(Card("RK Pharma", Day(day)));
        await ButtonIn(Page.Locator(".asd-bar"), "Not a delivery").ClickAsync();
        await ExpectCountAsync(Cards, 2);
        await ShowAsync("Not a delivery");
        await ExpectCountAsync(Cards, 1);
        await OpenAsync(Cards);
        await ButtonIn(Line("SKU-Amlodipine"), "Put back").ClickAsync();
        await ExpectTextAsync(Content, "Nothing here.");
        await ShowAsync("To check");
        await ExpectCountAsync(Cards, 3);

        // It needs a supplier.
        await OpenAsync(Card("No usual supplier", Day(day)));
        await Button("Save delivery (1)").ClickAsync();
        await ExpectTextAsync(Content.Locator(".mud-alert"), "Choose the supplier.");
        await SelectOptionAsync("Supplier", "RK Pharma");
        await Button("Save delivery (1)").ClickAsync();
        await ExpectCountAsync(Cards, 2);
        await AssertNoBlazorErrorAsync();

        // It can make an order that was never approved, so receiving shipments alone isn't enough.
        var staff = await ApiCreateStaffAsync("Airin", "Shipment List", "Shipment Add New", "Purchase Order List");
        await Context.ClearCookiesAsync();
        await LoginAsync(staff, StaffPassword);
        await GotoAppAsync("shipments");
        await ExpectTextAsync(Content, "Norvic");
        await ExpectCountAsync(Page.Locator("#addedStock"), 0);
        Assert.Equal(403, (await Page.APIRequest.GetAsync("/api/added-stock")).Status);
    }

    [Fact]
    public async Task ADelivery_ClosesTheOrderThatWasMadeForIt()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var (norvic, rk) = (await ApiCreateSupplierAsync("Norvic"), await ApiCreateSupplierAsync("RK Pharma"));
        var (biogesic, neozep) = (await AddAsync("Biogesic", norvic, 60, DateTime.Now), await AddAsync("Neozep", norvic, 20, DateTime.Now));
        await AddAsync("Bioflu", norvic, 10, DateTime.Today.AddDays(-2)); // before it was ordered
        async Task<(int Id, string Number)> OrderAsync(int supplier, params object[] lines)
        {
            var id = (await ApiPostAsync("/api/purchase-orders", new { supplierId = supplier, lines })).GetProperty("id").GetInt32();
            await ApiPostAsync($"/api/purchase-orders/{id}/approve", new { });
            return (id, (await ApiGetAsync($"/api/purchase-orders/{id}")).GetProperty("orderNumber").GetString()!);
        }
        var order = await OrderAsync(norvic, new { productId = biogesic, quantity = 60 }, new { productId = neozep, quantity = 30 });
        await OrderAsync(rk, new { productId = biogesic, quantity = 1 });

        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync("shipments/added-stock");
        var orderField = Content.Locator(".mud-select .mud-input-control").Filter(new() { Has = Page.Locator("label:has-text('Purchase order')") });
        await OpenAsync(Cards.Last);
        await ExpectTextAsync(orderField, "New order");
        await OpenAsync(Cards.First);
        await ExpectTextAsync(orderField, order.Number);
        await Button("Save delivery (2)").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText($"Saved as a shipment of {order.Number}."));
        await ExpectCountAsync(Cards, 1);

        await GotoInAppAsync($"purchase-orders/{order.Id}");
        await ExpectTextAsync(Content.Locator(".mud-chip").First, "Received (incomplete)"); // 20 of the 30 Neozep
        Assert.Equal(order.Number, Assert.Single(await ShipmentsAsync()).GetProperty("purchaseOrderNumber").GetString());
        await Button("Take back").ClickAsync();
        await ExpectTextAsync(Dialog, $"{order.Number} will be open again");
        await ButtonIn(Dialog, "Take back").ClickAsync();
        await ExpectCountAsync(Cards, 2);
        await GotoInAppAsync($"purchase-orders/{order.Id}");
        await ExpectTextAsync(Content.Locator(".mud-chip").First, "Approved");
        await AssertNoBlazorErrorAsync();
    }
}
