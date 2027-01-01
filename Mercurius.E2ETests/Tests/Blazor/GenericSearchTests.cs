using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>A typed generic name finds every brand of it, also the ones whose name doesn't say what is in them, wherever items are searched.</summary>
public class GenericSearchTests : BlazorTestBase
{
    public GenericSearchTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static readonly string[] Febuxostat = { "Febuxostat 40mg (Neogout)", "Atenurix 40mg", "Furic 40mg" };

    private ILocator Options => Page.Locator(".mud-popover-open .mud-list-item");

    private async Task MakeShopAsync(string businessType = "pharmacy")
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync(businessType);
        var generic = (await ApiPostAsync("/api/product-categories", new { name = "Generic Cap/Tab" })).GetProperty("id").GetInt32();
        var branded = (await ApiPostAsync("/api/product-categories", new { name = "Branded Cap/Tab" })).GetProperty("id").GetInt32();
        foreach (var name in new[] { "Alaxan FR", "Atenurix 40mg", "Biogesic 500mg", "Febuxostat 40mg (Neogout)", "Furic 40mg", "Losartan 50mg (Angel)" })
        {
            await ApiPostAsync("/api/products", new
            {
                name, productCode = $"G-{name.Split(' ')[0]}", productCategoryId = name.Contains('(') ? generic : branded, currentCostPrice = 5, currentSalePrice = 10
            });
        }
    }

    private Task WaitForCatalogAsync() => WaitUntilAsync("async () => (await window.mercuriusOfflineStore.getAllProducts()).length === 6");

    [Fact]
    public async Task OnTheSellPage_OnlineAndOffline()
    {
        await MakeShopAsync();
        await GotoAppAsync("sell");
        await WaitForCatalogAsync();
        var search = Page.Locator("#sellSearch");
        var names = Page.Locator(".sell-card .sell-name");

        foreach (var offline in new[] { false, true })
        {
            await Context.SetOfflineAsync(offline);
            await search.FillAsync("febuxostat");
            await Assertions.Expect(names).ToHaveTextAsync(Febuxostat, new() { Timeout = UiTimeoutMs }); // the one that says it first
            await Assertions.Expect(Page.Locator(".sell-card .generic-line")).ToHaveTextAsync(new[] { "Febuxostat 40mg", "Febuxostat 40mg" });
            await ExpectCountAsync(Page.Locator(".sell-card").First.Locator(".generic-line"), 0);
            await search.PressAsync("Enter");
            await ExpectVisibleAsync(Page.GetByText("More than one product matches").Last);

            // Only one has ibuprofen in it, and Enter adds it. With paracetamol: Biogesic, which is nothing else, comes first.
            await search.FillAsync("paracetamol");
            await Assertions.Expect(names).ToHaveTextAsync(new[] { "Biogesic 500mg", "Alaxan FR" }, new() { Timeout = UiTimeoutMs });
            await search.FillAsync("ibuprofen");
            await Assertions.Expect(names).ToHaveTextAsync(new[] { "Alaxan FR" }, new() { Timeout = UiTimeoutMs });
            await search.PressAsync("Enter");
            await ExpectTextAsync(ButtonIn(Page.Locator(".ticket-line").Filter(new() { HasTextString = "Alaxan FR" }), "Edit quantity"), offline ? "2" : "1");
            await ExpectTextAsync(Page.Locator("article.content"), offline ? "Offline: showing this computer's copy" : "Alaxan FR");
        }

        await Context.SetOfflineAsync(false);
        await ButtonIn(Page.Locator("article.content"), "List").ClickAsync();
        await search.FillAsync("atenurix");
        await ExpectTextAsync(Page.Locator(".generic-line"), "Febuxostat 40mg");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task InProducts_OnAComputerAndAPhone_OnlineAndOffline()
    {
        await MakeShopAsync();
        await GotoAppAsync("products");
        await WaitForCatalogAsync();
        var search = Page.Locator("#productSearch");
        await Assertions.Expect(search).ToHaveAttributeAsync("placeholder", "Name, generic name, SKU, barcode or category");
        var byName = Febuxostat.Order().ToArray(); // how the list is sorted
        var rows = Page.Locator(".mud-table-body tr.mud-table-row");

        foreach (var offline in new[] { false, true })
        {
            await Context.SetOfflineAsync(offline);
            await search.FillAsync("losartan");
            await ExpectCountAsync(rows, 1);
            await search.FillAsync("febuxostat 40 mg");
            await ExpectCountAsync(rows, 3);
            for (var i = 0; i < byName.Length; i++) await ExpectTextAsync(rows.Nth(i), byName[i]);
            await ExpectTextAsync(Row("Furic 40mg").Locator("td.prod-col .generic-line"), "Febuxostat 40mg");
            await ExpectCountAsync(Row("Neogout").Locator(".generic-line"), 0);
            await ExpectCountAsync(Page.Locator("#productsOfflineNotice"), offline ? 1 : 0);
        }

        await Context.SetOfflineAsync(false);
        await Page.SetViewportSizeAsync(390, 844);
        await ExpectVisibleAsync(Page.GetByTestId("product-card").Filter(new() { HasTextString = "Atenurix 40mg" }).Locator(".generic-line"));
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task InEveryBoxForAnItem()
    {
        await MakeShopAsync();
        await GotoAppAsync("adjustments");
        await WaitForCatalogAsync();
        await Page.WaitForFunctionAsync("() => navigator.serviceWorker && navigator.serviceWorker.controller !== null", null, new() { Timeout = 30000 });
        // Then without a connection, and with another text: the answer to the first one was saved.
        foreach (var offline in new[] { false, true })
        {
            await Context.SetOfflineAsync(offline);
            await Button("New Adjustment").ClickAsync();
            await FindsAsync(Dialog.GetByLabel("Product"), offline ? "febuxostat 40mg" : "febuxostat");
            await ExpectPickedAsync(Dialog.GetByLabel("Product"));
            await ButtonIn(Dialog, "Cancel").ClickAsync();
            await ExpectCountAsync(Dialog, 0);
        }
        await Context.SetOfflineAsync(false);

        await GotoInAppAsync("");
        await Page.GetByTestId("quick-order-add").ClickAsync();
        await FindsAsync(Dialog.GetByLabel("Item").First);
        await ExpectPickedAsync(Dialog.GetByLabel("Item").First);
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await GotoInAppAsync("receipt-names");
        await Button("Add name").ClickAsync();
        await FindsAsync(Dialog.GetByLabel("Means this product"));
        await ExpectPickedAsync(Dialog.GetByLabel("Means this product"));
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await GotoInAppAsync("stock-count");
        foreach (var offline in new[] { false, true })
        {
            await Context.SetOfflineAsync(offline);
            await Page.GetByTestId("count-search").Locator("xpath=self::input | .//input").FillAsync(offline ? "febuxostat 40mg" : "febuxostat");
            await Assertions.Expect(Page.Locator(".sc-name")).ToHaveTextAsync(Febuxostat, new() { Timeout = UiTimeoutMs });
            await ExpectCountAsync(Page.Locator(".sc-item .generic-line"), 2);
        }
        await Context.SetOfflineAsync(false);

        // The window for a barcode that no item has yet.
        await GotoInAppAsync("sell");
        await ExpectVisibleAsync(Page.Locator(".sell-card").First);
        await (await BarcodeScanner.PlugInAsync(Page)).ScanAsync("4800999000011");
        await Dialog.GetByLabel("Item", new() { Exact = true }).FillAsync("febuxostat");
        await Assertions.Expect(Dialog.Locator(".ubd-name")).ToHaveTextAsync(Febuxostat, new() { Timeout = UiTimeoutMs });
        await ExpectCountAsync(Dialog.Locator(".generic-line"), 2);
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await GotoInAppAsync("reports/item-sales");
        await FindsAsync(Page.GetByLabel("Item", new() { Exact = true }));
        await ExpectTextAsync(Page.Locator("article.content"), "Atenurix 40mg");

        await GotoInAppAsync("wholesale/new");
        await FindsAsync(Field("Product 1"));
        await ExpectPickedAsync(Field("Product 1"));

        await GotoAppAsync("shipments");
        await Button("Receive Shipment").ClickAsync();
        await FindsAsync(Page.GetByLabel("Add a product"));
        await ExpectCountAsync(Page.Locator("[aria-label='Remove Atenurix 40mg']"), 1);

        await GotoAppAsync("purchase-orders/new");
        await FindsAsync(Page.GetByLabel("Add an item"));
        await ExpectVisibleAsync(Page.Locator("[data-product='G-Atenurix']"));
        await AssertNoBlazorErrorAsync();
    }

    // Lists all three, with the generic name under the two that don't say it, and picks the second.
    private async Task FindsAsync(ILocator box, string typed = "febuxostat")
    {
        await box.ClickAsync();
        await box.PressSequentiallyAsync(typed, new() { Delay = 40 });
        await ExpectCountAsync(Options, 3);
        for (var i = 0; i < Febuxostat.Length; i++) await ExpectTextAsync(Options.Nth(i), Febuxostat[i]);
        await Assertions.Expect(Options.Locator(".generic-line")).ToHaveTextAsync(new[] { "Febuxostat 40mg", "Febuxostat 40mg" });
        await Options.Nth(1).ClickAsync();
    }

    private static Task ExpectPickedAsync(ILocator box) => Assertions.Expect(box).ToHaveValueAsync("Atenurix 40mg (G-Atenurix)", new() { Timeout = UiTimeoutMs });

    /// <summary>A shop that isn't a pharmacy has no generic names on its screens.</summary>
    [Fact]
    public async Task OtherBusinesses_DontSeeGenericNames()
    {
        await MakeShopAsync("retail");
        await GotoAppAsync("products");
        await Assertions.Expect(Page.Locator("#productSearch")).ToHaveAttributeAsync("placeholder", "Name, SKU, barcode or category");
        await ExpectVisibleAsync(Row("Atenurix 40mg"));
        await ExpectCountAsync(Page.Locator(".generic-line"), 0);
        await AssertNoBlazorErrorAsync();
    }
}
