using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// A barcode scanner on every screen that takes one: it finds the exact item, wherever the cursor is, and what it types stays out of the
/// box that has the cursor. A barcode that no item has yet is saved once, on the item the person picks.
/// </summary>
public class BarcodeScannerTests : BlazorTestBase
{
    public BarcodeScannerTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private const string Cetirizine = "4800361410816";
    private const string Salonpas = "4987188500012";
    private const string Unknown = "4800999000017";

    private BarcodeScanner _scanner = null!;

    private ILocator Search => Page.Locator("#sellSearch");
    private ILocator Line(string name) => Page.Locator(".ticket-line").Filter(new LocatorFilterOptions { HasTextString = name });
    private ILocator OpenList => Page.Locator(".mud-popover-open .mud-list-item");
    private ILocator Toast(string text) => Page.Locator(".mud-snackbar").Filter(new LocatorFilterOptions { HasTextString = text });

    private Task ExpectOnTicketAsync(string name, int quantity) => ExpectTextAsync(ButtonIn(Line(name), "Edit quantity"), $"{quantity}");
    private static Task ExpectValueAsync(ILocator box, string value) => Assertions.Expect(box).ToHaveValueAsync(value, new() { Timeout = UiTimeoutMs });

    private async Task<int> ProductAsync(string name, string? barcode = null, string? sku = null, decimal price = 10) =>
        (await ApiPostAsync("/api/products", new { name, productCode = sku ?? $"SKU-{Stamp()}", barcode, currentCostPrice = 5, currentSalePrice = price })).GetProperty("id").GetInt32();

    private async Task<string?> BarcodeAsync(int product) => (await ApiGetAsync($"/api/products/{product}")).GetProperty("barcode").GetString();

    // A business of its own. The first item is the one a search for Cetirizine's barcode finds first: it has that code as a part of its own.
    private async Task<(int Cetirizine, int Salonpas)> StartAsync()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ProductAsync("Aaa Aspirin", "1" + Cetirizine);
        return (await ProductAsync("Cetirizine", Cetirizine, price: 8), await ProductAsync("Salonpas", Salonpas, price: 40));
    }

    private async Task OpenAsync(string page)
    {
        await GotoAppAsync(page);
        _scanner = await BarcodeScanner.PlugInAsync(Page);
    }

    private async Task SwitchToAsync(string email)
    {
        await Context.ClearCookiesAsync();
        await LoginAsync(email, StaffPassword);
    }

    // ------------------------------------------------------------------ Sell

    [Fact]
    public async Task Sell_AddsTheItem_WhateverHasTheCursor()
    {
        await StartAsync();
        await OpenAsync("sell");
        await ExpectVisibleAsync(Page.Locator(".sell-card").First);

        await _scanner.ScanAsync(Cetirizine); // nothing was clicked yet
        await ExpectOnTicketAsync("Cetirizine", 1);
        await Search.FillAsync("salon");
        await _scanner.ScanAsync(Cetirizine);
        await ExpectOnTicketAsync("Cetirizine", 2);
        await ExpectValueAsync(Search, "salon");
        await ButtonIn(Line("Cetirizine"), "Increase quantity").ClickAsync();
        await _scanner.ScanAsync(Cetirizine);
        await ExpectOnTicketAsync("Cetirizine", 4);
        await Field("Notes").FillAsync("Deliver at 5");
        await _scanner.ScanAsync(Salonpas);
        await ExpectOnTicketAsync("Salonpas", 1);
        await ExpectValueAsync(Field("Notes"), "Deliver at 5");

        // While a window is open nothing is added behind it, and its own boxes keep what was typed.
        await ButtonIn(Line("Cetirizine"), "Edit quantity").ClickAsync();
        var quantity = Dialog.GetByLabel("Quantity", new() { Exact = true });
        await quantity.ClickAsync();
        await _scanner.ScanAsync(Salonpas);
        await ExpectVisibleAsync(Toast("Close this window first, then scan again."));
        await ExpectValueAsync(quantity, "4");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await Page.Locator("article.content button").Filter(new() { HasTextString = "Charge ₱72.00" }).ClickAsync(); // 4 x 8 + 40
        await Dialog.GetByLabel("Cash received").FillAsync("100");
        await _scanner.ScanAsync(Salonpas);
        await ExpectTextAsync(Dialog, "₱28.00");
        await ButtonIn(Dialog, "Charge Cash").ClickAsync();
        await ExpectTextAsync(Page.GetByTestId("last-sale"), "₱72.00");

        // Straight on with the next customer.
        await _scanner.ScanAsync(Salonpas);
        await ExpectOnTicketAsync("Salonpas", 1);
        await ExpectCountAsync(Page.Locator(".ticket-line"), 1);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>The next scan used to replace the look-up of the one before it, and add the item before that once more.</summary>
    [Fact]
    public async Task Sell_AddsEveryScanOnce_WhenTheyComeFasterThanTheAnswers()
    {
        await StartAsync();
        await OpenAsync("sell");
        await WaitUntilAsync("async () => (await window.mercuriusOfflineStore.getAllProducts()).length === 3");
        // Added after this device got its copy of the items, so each of these scans has to ask the server.
        await ProductAsync("Biogesic", "4800153130012");
        await ProductAsync("Decolgen", "4800153140011");
        await Page.EvaluateAsync("""
            () => {
                const real = window.fetch;
                window.fetch = async (...args) => {
                    if (String(args[0]?.url ?? args[0]).includes('code=')) await new Promise(r => setTimeout(r, 700));
                    return real(...args);
                };
            }
            """);

        foreach (var code in new[] { "4800153130012", "4800153140011", "4800153130012", Cetirizine, "4800153130012" }) await _scanner.ScanAsync(code);

        await ExpectOnTicketAsync("Biogesic", 3);
        await ExpectOnTicketAsync("Decolgen", 1);
        await ExpectOnTicketAsync("Cetirizine", 1);
        await ExpectCountAsync(Page.Locator(".ticket-line"), 3);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Sell_KnowsTheItem_HoweverItsCodeIsWrittenOrSent()
    {
        await StartAsync();
        await ProductAsync("Tylenol", "036000291452");       // American: 12 digits, which some scanners send as 13
        await ProductAsync("Shelf label", sku: "BIO-500");
        await ProductAsync("Soap Pink", "4801111111118");
        await ProductAsync("Soap White", "4801111111118");
        await OpenAsync("sell");
        await ExpectVisibleAsync(Page.Locator(".sell-card").First);

        await _scanner.ScanAsync("0036000291452");
        await _scanner.ScanAsync("036000291452");
        await ExpectOnTicketAsync("Tylenol", 2);
        await _scanner.ScanAsync("BIO-500");
        await ExpectOnTicketAsync("Shelf label", 1);
        await _scanner.ScanAsync(Cetirizine, ending: null);
        await ExpectOnTicketAsync("Cetirizine", 1);
        await _scanner.ScanAsync(Cetirizine, ending: "Tab");
        await ExpectOnTicketAsync("Cetirizine", 2);

        // Two items with one barcode: the person says which it is.
        await _scanner.ScanAsync("4801111111118");
        await Dialog.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Soap White") }).ClickAsync();
        await ExpectOnTicketAsync("Soap White", 1);
        await ExpectCountAsync(Line("Soap Pink"), 0);

        // Typed by hand it works from the search box, and what someone types stays in it.
        await Search.ClickAsync();
        await Search.PressSequentiallyAsync("salon", new() { Delay = 20 });
        await ExpectCountAsync(Page.Locator(".sell-card"), 1);
        await ExpectValueAsync(Search, "salon");
        await Search.PressAsync("Enter");
        await ExpectOnTicketAsync("Salonpas", 1);
        await ExpectValueAsync(Search, "");
        await Search.PressSequentiallyAsync(Salonpas, new() { Delay = 90 });
        await Search.PressAsync("Enter");
        await ExpectOnTicketAsync("Salonpas", 2);
        await AssertNoBlazorErrorAsync();
    }

    // ------------------------------------------------------------------ a barcode no item has yet

    [Fact]
    public async Task UnknownBarcode_IsSavedOnTheItemStaffPick_AndTheNextScanFindsIt()
    {
        await StartAsync();
        var syrup = await ProductAsync("Cough Syrup");
        var retired = await ProductAsync("Cough Lozenges", "4800777000018");
        await ApiPutAsync($"/api/products/{retired}", new { name = "Cough Lozenges", productCode = "OLD-1", barcode = "4800777000018", currentCostPrice = 5, currentSalePrice = 10, isActive = false });
        await ProductAsync("Cough Drops", "4800888000019");
        var cashier = await ApiCreateStaffAsync("Jay", "Create New Sale");
        await SwitchToAsync(await ApiCreateStaffAsync("Airin", "Create New Sale", "Product List Page", "Product Edit - Save Barcode"));

        await OpenAsync("sell");
        await ExpectVisibleAsync(Page.Locator(".sell-card").First);
        await _scanner.ScanAsync(Unknown);
        await ExpectTextAsync(Dialog, $"No item has the barcode {Unknown} yet.");
        await Assertions.Expect(Dialog.GetByLabel("Item", new() { Exact = true })).ToBeFocusedAsync(new() { Timeout = UiTimeoutMs });
        await Page.Keyboard.TypeAsync("cough", new() { Delay = 60 });
        await ExpectCountAsync(Dialog.GetByRole(AriaRole.Radio), 2); // not the one that isn't sold any more
        // An item's barcode can only be replaced by someone who edits products.
        await Assertions.Expect(Dialog.GetByRole(AriaRole.Radio, new() { NameRegex = new Regex("Cough Drops") })).ToBeDisabledAsync();
        await ExpectTextAsync(Dialog, "An item in grey already has a barcode.");
        await Dialog.GetByText("Cough Syrup").ClickAsync();
        await ButtonIn(Dialog, "Save barcode").ClickAsync();
        await ExpectVisibleAsync(Toast("Barcode saved on Cough Syrup."));
        await ExpectOnTicketAsync("Cough Syrup", 1); // the scan that asked counts
        await _scanner.ScanAsync(Unknown);
        await ExpectOnTicketAsync("Cough Syrup", 2);
        Assert.Equal(Unknown, await BarcodeAsync(syrup));

        // Someone who may not save barcodes is told, and sells on.
        await SwitchToAsync(cashier);
        await OpenAsync("sell");
        await ExpectVisibleAsync(Page.Locator(".sell-card").First);
        await _scanner.ScanAsync("4800777000018");
        await ExpectVisibleAsync(Toast("No item has the barcode 4800777000018. Someone who edits products can add it."));
        await ExpectCountAsync(Dialog, 0);
        await _scanner.ScanAsync(Unknown);
        await ExpectOnTicketAsync("Cough Syrup", 1);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Offline_ScansSell_AndABarcodeSavedThenIsSentLater()
    {
        await StartAsync();
        var syrup = await ProductAsync("Cough Syrup");
        await OpenAsync("sell");
        await Page.WaitForFunctionAsync("() => navigator.serviceWorker && navigator.serviceWorker.controller !== null", null, new() { Timeout = 30000 });
        await WaitUntilAsync("async () => (await window.mercuriusOfflineStore.getAllProducts()).length === 4");

        await Context.SetOfflineAsync(true);
        await ExpectTextAsync(Page.Locator("#syncIndicator"), "Offline");
        await _scanner.ScanAsync(Cetirizine);
        await ExpectOnTicketAsync("Cetirizine", 1);
        await _scanner.ScanAsync(Unknown);
        await Dialog.GetByLabel("Item", new() { Exact = true }).FillAsync("cough");
        await Dialog.GetByText("Cough Syrup").ClickAsync();
        await ButtonIn(Dialog, "Save barcode").ClickAsync();
        await ExpectVisibleAsync(Toast("Barcode · Cough Syrup: saved on this computer."));
        await ExpectOnTicketAsync("Cough Syrup", 1);
        await _scanner.ScanAsync(Unknown);
        await ExpectOnTicketAsync("Cough Syrup", 2);
        await ExpectTextAsync(Page.Locator("#syncIndicator"), "1 waiting");

        await Context.SetOfflineAsync(false);
        await Assertions.Expect(Page.Locator("#syncIndicator")).ToHaveCountAsync(0, new() { Timeout = 60000 });
        Assert.Equal(Unknown, await BarcodeAsync(syrup));
        await AssertNoBlazorErrorAsync();
    }

    // ------------------------------------------------------------------ products

    [Fact]
    public async Task Products_ScanShowsTheItem_AndOnTheProductFormItFillsTheBarcode()
    {
        await StartAsync();
        await OpenAsync("products");
        await ExpectCountAsync(Page.Locator(".mud-table-body tr.mud-table-row"), 3);
        await _scanner.ScanAsync(Salonpas);
        await ExpectCountAsync(Page.Locator(".mud-table-body tr.mud-table-row"), 1);
        await ExpectTextAsync(FirstRow, "Salonpas");
        await _scanner.ScanAsync(Salonpas.Replace("4987", "4988")); // not known: the owner can say here what it is, too
        await ExpectTextAsync(Dialog, "Which item is this?");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        // From the name's box, and from the category, which would otherwise go to the entry with the typed number.
        await ApiPostAsync("/api/product-categories", new { name = "Vitamins" });
        await GotoInAppAsync("products/new");
        await Field("Item name").FillAsync("Ascorbic Acid");
        await _scanner.ScanAsync(Unknown);
        await ExpectValueAsync(Field("Barcode"), Unknown);
        await ExpectValueAsync(Field("Item name"), "Ascorbic Acid");
        await SelectOptionAsync("Category", "Vitamins");
        await _scanner.ScanAsync("4800999000024");
        await ExpectValueAsync(Field("Barcode"), "4800999000024");
        await FillFieldAsync("SKU", "ASC-1");
        await FillFieldAsync(Page.GetByLabel("Sale price", new() { Exact = true }), "3");
        await Button("Create product").ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new() { Timeout = UiTimeoutMs });
        var saved = await ApiGetAsync($"/api/products/{Page.Url.Split('/').Last()}");
        Assert.Equal(("Ascorbic Acid", "4800999000024", "Vitamins"),
            (saved.GetProperty("name").GetString(), saved.GetProperty("barcode").GetString(), saved.GetProperty("categoryName").GetString()));
        await AssertNoBlazorErrorAsync();
    }

    // ------------------------------------------------------------------ orders, deliveries, adjustments

    [Fact]
    public async Task PurchaseOrder_ScansAddTheItem_AndLeaveTheSupplierAlone()
    {
        var (cetirizine, salonpas) = await StartAsync();
        await ApiCreateSupplierAsync("Zuellig");
        await OpenAsync("purchase-orders/new");
        await SelectOptionAsync("Supplier", "Zuellig");
        var supplier = Page.Locator(".mud-select").Filter(new() { HasTextString = "Supplier" }).First;

        // The cursor is still on the supplier, which goes to the entry with the number that is typed.
        await _scanner.ScanAsync(Cetirizine);
        await ExpectValueAsync(Field("Quantity"), "1");
        await ExpectTextAsync(supplier, "Zuellig");
        // In the box that opens the list of items: the list is out of the way again, and stays that way.
        await Field("Add an item").ClickAsync();
        await ExpectVisibleAsync(OpenList.First);
        await _scanner.ScanAsync(Salonpas);
        await ExpectCountAsync(Page.GetByLabel("Quantity"), 2);
        await ExpectCountAsync(OpenList, 0);
        await _scanner.ScanAsync(Cetirizine);
        await ExpectVisibleAsync(Toast("Cetirizine is already on this order. Quantity is now 2."));
        await Page.WaitForTimeoutAsync(600); // longer than it waits before it opens for someone typing
        await ExpectCountAsync(OpenList, 0);
        await ExpectValueAsync(Field("Add an item"), "");

        // A new item's window has a box for the barcode of its own.
        await Button("Create new item").ClickAsync();
        await Dialog.GetByLabel("Item name").FillAsync("Ascorbic Acid");
        await _scanner.ScanAsync(Unknown);
        await ExpectValueAsync(Dialog.GetByLabel("Barcode"), Unknown);
        await ExpectValueAsync(Dialog.GetByLabel("Item name"), "Ascorbic Acid");
        await ButtonIn(Dialog, "Cancel").ClickAsync();

        await Button("Create order").ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+$"), new() { Timeout = UiTimeoutMs });
        var order = await ApiGetAsync($"/api/purchase-orders/{Page.Url.Split('/').Last()}");
        Assert.Equal(new[] { (cetirizine, 2m), (salonpas, 1m) }, order.GetProperty("items").EnumerateArray()
            .Select(l => (l.GetProperty("productId").GetInt32(), l.GetProperty("quantity").GetDecimal())).Order());
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ReceiveShipment_ScanGoesToTheOrdersLine_OrAddsOne()
    {
        var (cetirizine, salonpas) = await StartAsync();
        var supplier = await ApiCreateSupplierAsync("Zuellig");
        var order = (await ApiPostAsync("/api/purchase-orders", new
        {
            supplierId = supplier, lines = new[] { new { productId = cetirizine, quantity = 12 }, new { productId = salonpas, quantity = 6 } }
        })).GetProperty("id").GetInt32();
        await ApiPostAsync($"/api/purchase-orders/{order}/approve", new { });
        await OpenAsync($"shipments?poId={order}");
        var received = Page.GetByLabel("Quantity received");
        await ExpectCountAsync(received, 2);
        var second = received.Nth(await ExpectedAtAsync("Salonpas"));

        // What was ordered is filled in already: the scan goes to that quantity, for when less came.
        await _scanner.ScanAsync(Salonpas);
        await Assertions.Expect(second).ToBeFocusedAsync(new() { Timeout = UiTimeoutMs });
        await Page.Keyboard.TypeAsync("5", new() { Delay = 50 });
        await Page.WaitForTimeoutAsync(200);
        await _scanner.ScanAsync("1" + Cetirizine); // not on the order
        await ExpectCountAsync(received, 3);
        await _scanner.ScanAsync("1" + Cetirizine);
        await ExpectVisibleAsync(Toast("Aaa Aspirin: quantity is now 2."));
        await ExpectValueAsync(second, "5");

        await Button("Save").ClickAsync();
        await ExpectTextAsync(FirstRow, "19"); // 12 + 5 + 2
        async Task<decimal> StockAsync(int product) => (await ApiGetAsync($"/api/products/{product}")).GetProperty("currentStock").GetDecimal();
        Assert.Equal((12m, 5m), (await StockAsync(cetirizine), await StockAsync(salonpas)));
        await AssertNoBlazorErrorAsync();
    }

    // Which of the lines, from the top, is the item's.
    private async Task<int> ExpectedAtAsync(string item) =>
        (await Page.Locator("[aria-label^='Remove ']").EvaluateAllAsync<string[]>("a => a.map(b => b.getAttribute('aria-label'))")).ToList().IndexOf($"Remove {item}");

    [Fact]
    public async Task Wholesale_Adjustment_AndQuickOrder_TakeTheScannedItem()
    {
        await StartAsync();
        await OpenAsync("wholesale/new");
        await Field("Product 1").ClickAsync();
        await ExpectVisibleAsync(OpenList.First);
        await _scanner.ScanAsync(Cetirizine);
        await ExpectValueAsync(Field("Product 1"), new Regex("^Cetirizine "));
        await ExpectCountAsync(OpenList, 0);
        await _scanner.ScanAsync(Salonpas);
        await ExpectValueAsync(Field("Product 2"), new Regex("^Salonpas "));
        await _scanner.ScanAsync(Cetirizine);
        await ExpectValueAsync(Page.GetByLabel("Quantity").Nth(0), "2");
        await ExpectValueAsync(Page.GetByLabel("Quantity").Nth(1), "1");
        // Typed quickly and picked from the list at once: the last letters, which could still have been a scan, don't end up behind the item.
        await Button("Add product").ClickAsync();
        await PickAutocompleteAsync(Field("Product 3"), "aspirin", "Aaa Aspirin");
        await Page.WaitForTimeoutAsync(300);
        await ExpectValueAsync(Field("Product 3"), new Regex(@"^Aaa Aspirin \(\S+\)$"));

        // Its window opens with the list of items open.
        await GotoInAppAsync("adjustments");
        await Button("New Adjustment").ClickAsync();
        await ExpectVisibleAsync(OpenList.First);
        await _scanner.ScanAsync(Cetirizine);
        await ExpectValueAsync(Dialog.GetByLabel("Product"), new Regex("^Cetirizine "));
        await ExpectCountAsync(OpenList, 0);
        await ExpectCountAsync(Dialog, 1);
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await GotoInAppAsync("");
        await Page.GetByTestId("quick-order-add").ClickAsync();
        await ExpectVisibleAsync(Dialog);
        await _scanner.ScanAsync(Salonpas);
        await ExpectValueAsync(Dialog.GetByLabel("Item").First, new Regex("^Salonpas "));
        await AssertNoBlazorErrorAsync();
    }

    private static Task ExpectValueAsync(ILocator box, Regex value) => Assertions.Expect(box).ToHaveValueAsync(value, new() { Timeout = UiTimeoutMs });

    // ------------------------------------------------------------------ stock count

    /// <summary>Scan, type the count, scan the next: the count is saved by the next scan, and a barcode never becomes one.</summary>
    [Fact]
    public async Task StockCount_EachScanSavesTheCountBefore_AndGoesToItsOwn()
    {
        var (cetirizine, salonpas) = await StartAsync();
        await OpenAsync("stock-count");
        ILocator RowOf(string name) => Page.GetByTestId("count-row").Filter(new() { HasTextString = name });
        ILocator Box(string name) => RowOf(name).GetByTestId("count-input").Locator("xpath=self::input | .//input");
        await ExpectCountAsync(Page.GetByTestId("count-row"), 3);
        var saves = new List<string>();
        Page.Request += (_, request) => { if (request.Method == "POST" && request.Url.EndsWith("/lines")) lock (saves) saves.Add(request.PostData ?? ""); };

        await _scanner.ScanAsync(Salonpas);
        await Assertions.Expect(Box("Salonpas")).ToBeFocusedAsync(new() { Timeout = UiTimeoutMs });
        await ExpectTextAsync(Page.GetByTestId("count-row").First, "Salonpas");
        await Page.Keyboard.TypeAsync("24", new() { Delay = 110 });
        await Page.WaitForTimeoutAsync(200);
        await _scanner.ScanAsync(Cetirizine);
        await Assertions.Expect(Box("Cetirizine")).ToBeFocusedAsync(new() { Timeout = UiTimeoutMs });
        await ExpectValueAsync(Box("Cetirizine"), "");
        await ExpectTextAsync(RowOf("Salonpas").GetByTestId("count-value"), "24");

        // Scanned again to look at it: nothing is saved, as its difference is with the stock at the time it was counted.
        await _scanner.ScanAsync(Salonpas);
        await ExpectValueAsync(Box("Salonpas"), "24");
        await Page.WaitForTimeoutAsync(200);
        await _scanner.ScanAsync(Cetirizine);
        await Assertions.Expect(Box("Cetirizine")).ToBeFocusedAsync(new() { Timeout = UiTimeoutMs });
        Assert.Single(saves);

        // Typed by hand where the count goes.
        await Box("Cetirizine").PressSequentiallyAsync(Salonpas, new() { Delay = 90 });
        await Page.Keyboard.PressAsync("Enter");
        await ExpectVisibleAsync(Toast($"{Salonpas} is a barcode, not a count."));
        await Box("Cetirizine").FillAsync("7");
        await Page.Keyboard.PressAsync("Enter");
        await ExpectTextAsync(RowOf("Cetirizine").GetByTestId("count-value"), "7");

        var lines = (await ApiGetAsync($"/api/stock-count?period={DateTime.Now:yyyy-MM}&filter=counted")).GetProperty("items").EnumerateArray()
            .Select(i => (i.GetProperty("productId").GetInt32(), i.GetProperty("count").GetProperty("countedQuantity").GetDecimal())).Order();
        Assert.Equal(new[] { (cetirizine, 7m), (salonpas, 24m) }.Order(), lines);
        await AssertNoBlazorErrorAsync();
    }
}
