using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Adjustments, batches, purchase orders and shipments: the parts the receiving and order tests don't cover.</summary>
public class StockScreensTests : BlazorTestBase
{
    public StockScreensTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Rows => Page.Locator(".mud-table-body tr.mud-table-row");

    private async Task<decimal> StockAsync(int productId) =>
        (await ApiGetAsync($"/api/products/{productId}")).GetProperty("currentStock").GetDecimal();

    [Fact]
    public async Task Adjustments_AddAndRemoveStock_ThenFoundAndOpened()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var gauze = await ApiCreateProductAsync("Gauze Pad", stock: 10);
        await ApiCreateProductAsync("Cotton Roll", stock: 10);
        await ApiPostAsync("/api/adjustment-reasons", new { name = "Water damage", isInbound = false });
        await ApiPostAsync("/api/adjustment-reasons", new { name = "Found in storage", isInbound = true });
        await GotoAppAsync("adjustments");

        async Task AdjustAsync(string product, string reason, string quantity, string note)
        {
            await Button("New Adjustment").ClickAsync();
            await PickAutocompleteAsync(Dialog.GetByLabel("Product"), product, product);
            await SelectOptionAsync("Reason", reason, Dialog);
            await FillFieldAsync(Dialog.GetByLabel("Quantity"), quantity);
            await FillFieldAsync(Dialog.GetByLabel("Note"), note);
            await ButtonIn(Dialog, "Save").ClickAsync();
            await ExpectCountAsync(Dialog, 0);
        }

        await Button("New Adjustment").ClickAsync();
        await ButtonIn(Dialog, "Save").ClickAsync();
        await ExpectTextAsync(Dialog, "Product, reason, and a positive quantity are required.");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await AdjustAsync("Gauze Pad", "Water damage", "3", "Roof leak");
        await ExpectCountAsync(Rows, 1);
        await AdjustAsync("Gauze Pad", "Found in storage", "5", "Back shelf");
        await ExpectCountAsync(Rows, 2);
        await AdjustAsync("Cotton Roll", "Water damage", "1", "Roof leak");
        await ExpectCountAsync(Rows, 3);
        Assert.Equal(12m, await StockAsync(gauze));

        await Page.GetByPlaceholder("Product, SKU or note").FillAsync("back shelf");
        await ExpectCountAsync(Rows, 1);
        await FirstRow.ClickAsync();
        var details = Page.GetByTestId("adjustment-details");
        await ExpectTextAsync(details, "Gauze Pad");
        await ExpectTextAsync(details, "+5");
        await ExpectTextAsync(details, "Found in storage");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Batches_AreChecked_AndMayHaveNoExpiry()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Batch Item", price: 10);
        await GotoAppAsync($"medicine-batches/{product}");
        await ExpectVisibleAsync(Page.GetByText("No batches yet."));

        await Button("Add Batch").ClickAsync();
        await Button("Save").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Batch number and a positive initial quantity are required."));
        await FillFieldAsync("Batch #", "LOT-77");
        await FillFieldAsync("Unit cost", "4.25");
        await FillFieldAsync("Unit sale price", "9.75");
        await FillFieldAsync("Quantity", "24");
        await Button("Save").ClickAsync();

        var row = Row("LOT-77");
        await ExpectTextAsync(row, "No expiry");
        await ExpectTextAsync(row, "24 / 24");
        // The oldest batch with stock sets the price.
        var saved = await ApiGetAsync($"/api/products/{product}");
        Assert.Equal(24m, saved.GetProperty("currentStock").GetDecimal());
        Assert.Equal(9.75m, saved.GetProperty("currentSalePrice").GetDecimal());

        // The form starts empty for the next one.
        await Button("Add Batch").ClickAsync();
        await Assertions.Expect(Field("Batch #")).ToHaveValueAsync("");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task PurchaseOrders_FoundByTextAndStatus_MarkedSent_AndADraftDiscarded()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Order Item");
        var north = await ApiCreateSupplierAsync("North Pharma");
        var south = await ApiCreateSupplierAsync("South Pharma");
        var lines = new[] { new { productId = product, quantity = 10, estimatedUnitCost = 5 } };
        await ApiPostAsync("/api/purchase-orders", new { supplierId = north, lines });
        await ApiPostAsync("/api/purchase-orders", new { draft = true, supplierId = south, lines });
        await GotoAppAsync("purchase-orders");
        await ExpectCountAsync(Rows, 2);

        await Field("Search order # or supplier").FillAsync("north");
        await ExpectCountAsync(Rows, 1);
        await Field("Search order # or supplier").FillAsync("");
        await SelectOptionAsync("Status", "Draft");
        await ExpectCountAsync(Rows, 1);
        await ExpectTextAsync(FirstRow, "South Pharma");

        // The draft is asked about, then gone.
        await FirstRow.Locator("code").ClickAsync();
        await Button("Discard draft").ClickAsync();
        await ButtonIn(Dialog, "Keep it").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await Button("Discard draft").ClickAsync();
        await ButtonIn(Dialog, "Discard").ClickAsync();
        await Page.WaitForURLAsync("**/purchase-orders", new() { Timeout = UiTimeoutMs });
        await ExpectCountAsync(Rows, 1);

        // Approved from the list, sent from the order.
        await ButtonIn(Row("North Pharma"), "Approve").ClickAsync();
        await ExpectTextAsync(Row("North Pharma"), "Approved");
        await Row("North Pharma").Locator("code").ClickAsync();
        await Button("Mark sent").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Marked as sent to the supplier."));
        await ExpectCountAsync(Button("Mark sent"), 0);
        await ExpectVisibleAsync(Page.GetByRole(AriaRole.Link, new() { Name = "Receive shipment" }));
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Shipments_AreFoundBySupplierAndTrackingNumber()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Shipped Item");
        foreach (var (supplier, tracking) in new[] { ("East Supply", "EXP-111"), ("West Supply", "EXP-222") })
        {
            await ApiPostAsync("/api/shipments", new
            {
                syncId = Guid.NewGuid(), statusId = 2, supplierId = await ApiCreateSupplierAsync(supplier), trackingNumber = tracking,
                items = new[] { new { productId = product, quantity = 6, unitCost = 5, unitSalePrice = 10 } }
            });
        }
        await GotoAppAsync("shipments");
        await ExpectCountAsync(Rows, 2);
        var search = Field("Search supplier, tracking #, order or status");
        await search.FillAsync("east");
        await ExpectCountAsync(Rows, 1);
        await ExpectTextAsync(FirstRow, "EXP-111");
        await search.FillAsync("222");
        await ExpectTextAsync(FirstRow, "West Supply");
        await search.FillAsync("nothing like it");
        await ExpectCountAsync(Rows, 0);
        Assert.Equal(12m, await StockAsync(product));
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// A count saved while a search was still loading: the search's answer no longer lists the item under
    /// "To count", and used to take the row away the moment it was saved.
    /// </summary>
    [Fact]
    public async Task StockCount_SavedWhileASearchLoads_StaysOnScreen()
    {
        await LoginAsAdminAsync();
        var email = await SignInToNewBusinessAsync();
        await ApiCreateProductAsync("Slow Search Item", stock: 10);

        // No service worker, so the search's answer can be held back here.
        await using var context = await Fixture.Browser.Browser.NewContextAsync(new() { BaseURL = BaseUrl, ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        await page.GotoAsync(LoginPath + "?view=form");
        await page.FillAsync("#email", email);
        await page.FillAsync("#password", StaffPassword);
        await page.ClickAsync("#loginSubmit");
        await page.WaitForURLAsync(url => !url.Contains(LoginPath), new() { Timeout = 30000 });
        await page.GotoAsync("/stock-count");
        await page.Locator(".page[data-interactive='true']").WaitForAsync(new() { Timeout = BootTimeoutMs });
        var row = page.GetByTestId("count-row").Filter(new() { HasTextString = "Slow Search Item" });
        await ExpectCountAsync(row, 1);

        var saved = new TaskCompletionSource();
        var searching = new TaskCompletionSource();
        await page.RouteAsync(url => url.Contains("/api/stock-count?") && url.Contains("search=Slow"), async route =>
        {
            searching.TrySetResult();
            await saved.Task;
            await route.ContinueAsync();
        });
        await page.GetByTestId("count-search").Locator("xpath=self::input | .//input").FillAsync("Slow");
        await searching.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await row.GetByTestId("count-input").Locator("xpath=self::input | .//input").FillAsync("8");
        await row.GetByTestId("count-save").ClickAsync();
        await Assertions.Expect(row.GetByTestId("count-value")).ToHaveTextAsync("8", new() { Timeout = UiTimeoutMs });

        await page.RunAndWaitForResponseAsync(() => { saved.SetResult(); return Task.CompletedTask; }, r => r.Url.Contains("search=Slow"));
        await page.WaitForTimeoutAsync(500);
        await Assertions.Expect(row.GetByTestId("count-value")).ToHaveTextAsync("8");
    }
}
