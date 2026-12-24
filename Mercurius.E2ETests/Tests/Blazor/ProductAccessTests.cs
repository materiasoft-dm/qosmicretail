using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// The product page for staff who may change only part of a product, who gets to see a cost, and "Adjust stock", which for
/// staff waits until someone approves it.
/// </summary>
public class ProductAccessTests : BlazorTestBase
{
    public ProductAccessTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static readonly string[] Trusted =
    {
        "Create New Sale", "Product List Page", "Product Edit - Details", "Product Edit - Sale Price", "Product List Page - Show Cost Price", "Adjustments Request"
    };

    private ILocator Heading => Page.Locator("article.content h4");
    private ILocator Waiting => Page.GetByTestId("stock-change-waiting");
    private ILocator Changes => Page.GetByTestId("stock-change");

    private async Task SwitchToAsync(string email)
    {
        await Context.ClearCookiesAsync();
        await LoginAsync(email, StaffPassword);
    }

    private Task ExpectValueAsync(string label, string value) =>
        Assertions.Expect(Field(label)).ToHaveValueAsync(value, new() { Timeout = UiTimeoutMs });

    private Task ExpectLockedAsync(string label) => Assertions.Expect(Field(label)).ToHaveAttributeAsync("readonly", new Regex(".*"));

    private async Task<decimal> StockAsync(int product) => (await ApiGetAsync($"/api/products/{product}")).GetProperty("currentStock").GetDecimal();

    // Opens "Adjust stock" on the product's page and fills it in. A new business has no reasons of its own, so the only one for each way is chosen already.
    private async Task AdjustAsync(string newStock, string difference, string note, string button)
    {
        await Button("Adjust stock").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("New stock"), newStock);
        await ExpectTextAsync(Dialog.GetByTestId("stock-difference"), difference);
        await FillFieldAsync(Dialog.GetByLabel("Note (optional)"), note);
        await ButtonIn(Dialog, button).ClickAsync();
        await ExpectCountAsync(Dialog, 0);
    }

    [Fact]
    public async Task TrustedStaff_ChangeDetailsAndPriceOnAPhone_AndTheTillChargesTheNewPrice()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Paracetamol", price: 10, stock: 20, cost: 5);
        await SwitchToAsync(await ApiCreateStaffAsync("Ghen", Trusted));

        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync("products");
        await Page.GetByTestId("product-card").ClickAsync();
        await Page.WaitForURLAsync($"**/products/{product}");
        await ExpectValueAsync("Cost price", "5.00");
        foreach (var locked in new[] { "Cost price", "Markup %", "Wholesale price", "SKU", "Stock", "Lead time (days)" }) await ExpectLockedAsync(locked);
        await ExpectCountAsync(Button("Choose photo"), 0);
        await ExpectCountAsync(Page.Locator("article.content .mud-switch"), 0);

        // Discarded: what was there is back.
        await ExpectCountAsync(Button("Discard changes"), 0);
        await FillFieldAsync("Item name", "Oops");
        await Button("Discard changes").ClickAsync();
        await ExpectValueAsync("Item name", "Paracetamol");
        await ExpectCountAsync(Button("Discard changes"), 0);

        // Leaving with something typed asks first.
        await FillFieldAsync("Remarks", "Fast moving");
        await Button("Back").ClickAsync();
        await ExpectTextAsync(Dialog, "Leave without saving?");
        await ButtonIn(Dialog, "Stay").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectValueAsync("Remarks", "Fast moving");

        await FillFieldAsync("Item name", "Paracetamol 500mg");
        await FillFieldAsync("Low stock warning", "15");
        await FillFieldAsync("Sale price", "12");
        await Button("Save changes").ClickAsync();
        await ExpectTextAsync(Heading, "Paracetamol 500mg");
        var saved = await ApiGetAsync($"/api/products/{product}");
        Assert.Equal(("Fast moving", 15m, 12m, 140m, 5m),
            (saved.GetProperty("note").GetString(), saved.GetProperty("lowStockCount").GetDecimal(), saved.GetProperty("currentSalePrice").GetDecimal(),
                saved.GetProperty("markUpPercentage").GetDecimal(), saved.GetProperty("currentCostPrice").GetDecimal()));

        // The price holds after a sale too (it used to go back to the batch's own).
        await ApiPostAsync("/api/sales/checkout", new
        {
            syncId = Guid.NewGuid(), paymentMethod = "Cash", amountReceived = 100, items = new[] { new { productId = product, quantity = 2, unitPrice = 12m } }
        });
        Assert.Equal(12m, (await ApiGetAsync($"/api/products/{product}")).GetProperty("currentSalePrice").GetDecimal());

        // Who changed what is in the item's history, and the rest of the product stays out of reach.
        await Page.GetByRole(AriaRole.Tab, new() { Name = "History" }).ClickAsync();
        await ExpectTextAsync(Page.Locator("#historyTimeline"), "Sale price: 10.00 → 12.00");
        await ExpectTextAsync(Page.Locator("#historyTimeline"), "by Ghen");
        Assert.Equal(403, (await Page.APIRequest.PutAsync($"/api/products/{product}", new() { DataObject = new { name = "Mine", productCode = "X", currentCostPrice = 1 } })).Status);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task OtherStaff_SeeNoCostAnywhere_AndCanOnlyLook()
    {
        await LoginAsAdminAsync();
        var owner = await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Paracetamol", price: 10, stock: 20, cost: 7.77m);
        var supplier = await ApiCreateSupplierAsync("Zuellig");
        var order = (await ApiPostAsync("/api/purchase-orders", new { supplierId = supplier, lines = new[] { new { productId = product, quantity = 10, estimatedUnitCost = 7.77m } } }))
            .GetProperty("id").GetInt32();
        await SwitchToAsync(await ApiCreateStaffAsync("Airin", "Create New Sale", "Product List Page", "Purchase Order List", "Purchase Order Create"));

        await GotoAppAsync($"products/{product}");
        await ExpectValueAsync("Sale price", "10.00");
        foreach (var locked in new[] { "Item name", "Barcode", "Sale price", "Low stock warning", "Description", "Remarks" }) await ExpectLockedAsync(locked);
        await ExpectCountAsync(Page.GetByLabel("Cost price"), 0);
        await ExpectCountAsync(Page.GetByLabel("Markup %"), 0);
        await ExpectCountAsync(Button("Save changes"), 0);
        await ExpectCountAsync(Button("Adjust stock"), 0);

        var content = Page.Locator("article.content");
        foreach (var (page, shows) in new[]
                 {
                     ("products", "Paracetamol"), ($"products/{product}", "Low stock warning"), ($"products/{product}?tab=history", "Item created"), ($"medicine-batches/{product}", "20 / 20"),
                     ($"purchase-orders/{order}", "Paracetamol"), ("purchase-orders/new", "Search above")
                 })
        {
            await GotoInAppAsync(page);
            await ExpectTextAsync(content, shows);
            await Assertions.Expect(content).Not.ToContainTextAsync(new Regex("7\\.77|cost|markup", RegexOptions.IgnoreCase));
        }
        // Not only off the screen: the server doesn't send it.
        foreach (var url in new[] { "products?page=1&pageSize=50", $"products/{product}", $"products/{product}/history", $"medicine-batches?productId={product}", $"purchase-orders/{order}" })
        {
            var answer = await Page.APIRequest.GetAsync($"/api/{url}");
            Assert.True(answer.Ok, $"{url} answered {answer.Status}");
            Assert.DoesNotContain("7.77", await answer.TextAsync());
        }

        // An order they make still tells the owner what it comes to.
        await GotoInAppAsync("purchase-orders/new");
        await SelectOptionAsync("Supplier", "Zuellig");
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), "Paracetamol", "Paracetamol");
        await Button("Create order").ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+$"), new() { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
        var theirs = Regex.Match(Page.Url, @"\d+$").Value;
        await SwitchToAsync(owner);
        await GotoAppAsync($"purchase-orders/{theirs}");
        await ExpectTextAsync(Page.Locator("article.content"), "₱7.77");
    }

    [Fact]
    public async Task AdjustStock_ByStaff_WaitsForApproval_ThenMovesTheStock()
    {
        await LoginAsAdminAsync();
        var owner = await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Paracetamol", price: 10, stock: 20);
        var ghen = await ApiCreateStaffAsync("Ghen", Trusted);
        await SwitchToAsync(ghen);
        await Page.SetViewportSizeAsync(390, 844);

        await GotoAppAsync($"products/{product}");
        await Button("Adjust stock").ClickAsync();
        await ButtonIn(Dialog, "Send for approval").ClickAsync();
        await ExpectTextAsync(Dialog, "Enter the new stock first.");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await AdjustAsync("17", "Takes off 3", "Crushed box", "Send for approval");
        await ExpectTextAsync(Waiting, "−3 waiting for approval");
        await AdjustAsync("21", "Adds 1", "Behind the shelf", "Send for approval");
        await ExpectCountAsync(Waiting, 2);
        await ExpectValueAsync("Stock", "20");
        await ButtonIn(Waiting.Filter(new() { HasTextString = "+1" }), "Take back").ClickAsync();
        await ExpectCountAsync(Waiting, 1);
        await AdjustAsync("25", "Adds 5", "Counted twice", "Send for approval");
        await ExpectCountAsync(Waiting, 2);
        Assert.Equal(20m, await StockAsync(product));

        // Their own list, with nothing to approve; the server refuses too.
        await GotoInAppAsync("stock-approvals");
        await ExpectCountAsync(Changes, 2);
        await ExpectCountAsync(Button("Approve"), 0);
        var id = (await ApiGetAsync("/api/stock-changes")).GetProperty("items")[0].GetProperty("id").GetInt32();
        Assert.Equal(403, (await Page.APIRequest.PostAsync($"/api/stock-changes/{id}/approve")).Status);

        // The bell tells the owner.
        await SwitchToAsync(owner);
        await GotoAppAsync("");
        await ExpectTextAsync(Page.Locator("#bellCount"), "2");
        await Page.Locator("#bell").ClickAsync();
        await Page.Locator("#bellPanel").GetByText("2 stock changes to approve").ClickAsync();
        await Page.WaitForURLAsync("**/stock-approvals");
        await ExpectCountAsync(Page.Locator("#bellPanel"), 0);
        var crushed = Changes.Filter(new() { HasTextString = "Crushed box" });
        await ExpectTextAsync(crushed, "20 → 17");
        await ExpectTextAsync(crushed, "Ghen");
        await ButtonIn(crushed, "Approve").ClickAsync();
        await ExpectCountAsync(Changes, 1);
        Assert.Equal(17m, await StockAsync(product));

        await ExpectTextAsync(Changes, "The stock was 20 when this was asked for.");
        await ButtonIn(Changes, "Decline").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("Why? (optional)"), "Count again please");
        await ButtonIn(Dialog, "Decline").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Nothing is waiting for approval."));
        await ExpectCountAsync(Page.Locator("#bellCount"), 0);
        Assert.Equal(17m, await StockAsync(product));

        // Recorded as an adjustment by whoever asked, with who approved it.
        await GotoInAppAsync("adjustments");
        await ExpectVisibleAsync(Page.GetByTestId("adjustment-card").Or(Row("Crushed box")).First);
        var adjustment = (await ApiGetAsync("/api/adjustments")).GetProperty("items")[0];
        Assert.Contains("Ghen", adjustment.GetProperty("recordedBy").GetString());
        Assert.False(string.IsNullOrEmpty(adjustment.GetProperty("approvedBy").GetString()));

        // The owner's own change doesn't wait.
        await GotoInAppAsync($"products/{product}");
        await AdjustAsync("30", "Adds 13", "Recount", "Change stock");
        await ExpectValueAsync("Stock", "30");
        Assert.Equal(30m, await StockAsync(product));

        // Whoever asked is told what was decided, and why. Once: after they looked, it no longer counts.
        await SwitchToAsync(ghen);
        await GotoAppAsync("stock-approvals");
        await ExpectTextAsync(Page.Locator("#bellCount"), "2");
        await Page.Locator("#bell").ClickAsync();
        await ExpectTextAsync(Page.Locator("#bellPanel"), "Your stock change was approved");
        await ExpectTextAsync(Page.Locator("#bellPanel"), "Paracetamol, +5. Count again please");
        await ExpectCountAsync(Page.Locator("#bellCount"), 0);
        await Page.Keyboard.PressAsync("Escape");
        await ExpectCountAsync(Page.Locator("#bellPanel"), 0);
        await ExpectVisibleAsync(Page.GetByText("Nothing is waiting for approval."));
        await Page.Locator(".mud-chip").GetByText("Decided").ClickAsync();
        await ExpectCountAsync(Changes, 3);
        await ExpectTextAsync(Changes.Filter(new() { HasTextString = "Counted twice" }), "Count again please");
        await ExpectTextAsync(Changes.Filter(new() { HasTextString = "Crushed box" }), "Approved by");
        await ExpectTextAsync(Changes.Filter(new() { HasTextString = "Behind the shelf" }), "Withdrawn");
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>Both kinds of change are kept on the device without a connection, and each is sent once.</summary>
    [Fact]
    public async Task PriceAndStock_ChangedOffline_AreSentOnceWhenBackOnline()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Paracetamol", price: 10, stock: 20);
        await SwitchToAsync(await ApiCreateStaffAsync("Ghen", Trusted));

        // Opened online once, under the service worker, so the page and its data are on the device.
        await GotoAppAsync($"products/{product}");
        await Page.WaitForFunctionAsync("() => navigator.serviceWorker && navigator.serviceWorker.controller !== null", null, new() { Timeout = 30000 });
        await Page.ReloadAsync();
        await WaitForInteractiveAsync();
        await WaitUntilAsync($"async () => !!(await (await caches.open('mercurius-data')).match(location.origin + '/api/stock-changes/product/{product}'))");
        await Context.SetOfflineAsync(true);
        await Page.ReloadAsync();
        await WaitForInteractiveAsync();

        await FillFieldAsync("Sale price", "12");
        await Button("Save changes").ClickAsync();
        await ExpectTextAsync(Page.Locator("#syncIndicator"), "1 waiting");
        await ExpectValueAsync("Sale price", "12.00");
        await AdjustAsync("17", "Takes off 3", "Crushed box", "Send for approval");
        await ExpectTextAsync(Page.Locator("#syncIndicator"), "2 waiting");
        await GotoInAppAsync("outbox");
        await ExpectVisibleAsync(Page.GetByText("Product edit").First);
        await ExpectVisibleAsync(Page.GetByText("Stock change").First);

        await Context.SetOfflineAsync(false);
        await Assertions.Expect(Page.Locator("#syncIndicator")).ToHaveCountAsync(0, new() { Timeout = 60000 });
        Assert.Equal(12m, (await ApiGetAsync($"/api/products/{product}")).GetProperty("currentSalePrice").GetDecimal());
        Assert.Equal(-3m, Assert.Single((await ApiGetAsync("/api/stock-changes")).GetProperty("items").EnumerateArray()).GetProperty("difference").GetDecimal());
        Assert.Equal(20m, await StockAsync(product));
        await AssertNoBlazorErrorAsync();
    }
}
