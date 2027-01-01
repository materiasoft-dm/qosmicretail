using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>"Order low stock": from the dashboard, the bell or the order form to a purchase order with what is running low.</summary>
public class LowStockOrderTests : BlazorTestBase
{
    public LowStockOrderTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Item(string name) => Dialog.Locator(".lsd-list li").Filter(new() { HasTextString = name });
    private ILocator Items => Dialog.Locator(".lsd-list li:not(.lsd-heading)");
    private ILocator Headings => Dialog.Locator(".lsd-heading");
    private ILocator SoldOutIn(int months) => Dialog.Locator("[aria-labelledby='lowStockMonthsLabel']").GetByText($"{months}", new() { Exact = true });
    private ILocator Lines => Page.Locator(".po-line");
    private ILocator StockWatch => Page.Locator("[data-widget='StockWarningWidget']");
    private ILocator Watched => StockWatch.Locator(".widget-list li");

    private async Task SellAsync(int product, int quantity, int daysAgo = 1) => await ApiPostAsync("/api/sales/offline-sync", new
    {
        syncId = Guid.NewGuid(), createdAtUtc = DateTime.UtcNow.AddDays(-daysAgo), paymentMethod = "Cash", amountReceived = quantity * 10m, items = new[] { new { productId = product, quantity, unitPrice = 10m } }
    });

    [Fact]
    public async Task WhatRunsLow_GoesOnADraft_AndIsThenNoLongerListed()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync(); // to its dashboard
        await ExpectTextAsync(StockWatch, "Nothing is running low.");
        await ApiCreateSupplierAsync("Zuellig");
        var biogesic = await ApiCreateProductAsync("Biogesic", price: 10, stock: 40, cost: 4);
        var neozep = await ApiCreateProductAsync("Neozep", price: 10, stock: 30, cost: 6);
        await ApiCreateProductAsync("Never sold", stock: 1);
        await SellAsync(biogesic, 37); // 3 left, enough for two days
        await SellAsync(neozep, 30); // none left
        await SellAsync(await ApiCreateProductAsync("Tuseran", price: 10, stock: 6, cost: 1), 6, daysAgo: 130);

        // The dashboard has the same items: not what never sold, nor what sold out over three months ago.
        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync("");
        await ExpectTextAsync(StockWatch, "1 sold out in the last 3 months, 1 running low");
        await ExpectCountAsync(Watched, 2);
        await Assertions.Expect(Watched.First).ToHaveTextAsync(new Regex(@"^\s*NeozepSold out \d+ \w+( \d+)?\s*Out\s*0\s*$"));
        await Assertions.Expect(Watched.Last).ToHaveTextAsync(new Regex(@"^\s*Biogesic37 sold in 30 days\s*Low\s*3\s*$"));
        await Page.Locator("#orderLowStock").ClickAsync();
        await ExpectCountAsync(Items, 2);
        await ExpectTextAsync(Headings.First, "Sold out");
        await ExpectTextAsync(Headings.Last, "Running low");
        await ExpectTextAsync(Items.First, "Neozep");
        await ExpectTextAsync(Item("Neozep"), "30 sold in the 30 days before");
        await ExpectTextAsync(Item("Neozep"), "14 to order");
        await ExpectTextAsync(Item("Biogesic"), "15 to order"); // 37 a month for two weeks is 17.3, less the 3 left
        await ExpectTextAsync(Dialog.Locator(".lsd-total"), "₱144.00"); // 14 x 6 + 15 x 4

        // Further back, more has sold out. It is ticked like the rest was, and gone again with fewer months.
        await SoldOutIn(6).ClickAsync();
        await ExpectCountAsync(Items, 3);
        await ExpectTextAsync(Item("Tuseran"), "3 to order");
        await ExpectTextAsync(Dialog.Locator(".lsd-total"), "₱147.00");
        await SoldOutIn(1).ClickAsync();
        await ExpectCountAsync(Items, 2);
        await ExpectTextAsync(Dialog.Locator(".lsd-total"), "₱144.00");

        // What sold out can be left out as a whole.
        await Dialog.Locator("#lowStockSoldOut").ClickAsync();
        await ExpectTextAsync(Page.Locator("#addLowStockItems"), "Add 1 item");
        await Dialog.Locator("[aria-labelledby='lowStockDaysLabel']").GetByText("1 month").ClickAsync();
        await ExpectTextAsync(Item("Biogesic"), "34 to order");
        await ExpectTextAsync(Dialog.Locator(".lsd-total"), "₱136.00");
        await Page.Locator("#addLowStockItems").ClickAsync();

        await ExpectCountAsync(Dialog, 0);
        await ExpectCountAsync(Lines, 1);
        await Assertions.Expect(Lines.GetByLabel("Quantity")).ToHaveValueAsync("34");
        await Assertions.Expect(Lines.GetByLabel("Unit cost")).ToHaveValueAsync("4.00");
        await SelectOptionAsync("Supplier", "Zuellig");
        await Button("Save draft").ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+$"), new() { Timeout = UiTimeoutMs });
        await ExpectTextAsync(Page.Locator("article.content"), "₱136.00");

        // What is on that draft isn't ordered twice. The bell's link opens the list too, also when the form is already open.
        await GotoInAppAsync("purchase-orders/new");
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), "Never", "Never sold");
        await Page.Locator("#bell").ClickAsync();
        await ExpectTextAsync(Page.Locator("#bellPanel"), "1 item is running low");
        await Page.Locator("#bellPanel").GetByText("1 item is running low").ClickAsync();
        await ExpectCountAsync(Items, 1);
        await ExpectTextAsync(Item("Neozep"), "14 to order");
        await Page.Locator("#addLowStockItems").ClickAsync();
        await ExpectCountAsync(Lines, 2);
        // It is on this order now, though not saved yet.
        await Page.Locator("#addLowStock").ClickAsync();
        await ExpectTextAsync(Dialog, "Nothing else is running low.");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Lines, 2);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task BrandsOfOneGeneric_AreOneEntry_AndTheGenericNameCanBeChangedOnTheItem()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiCreateSupplierAsync("RK Pharma");
        var category = (await ApiPostAsync("/api/product-categories", new { name = "Generic Cap/Tab" })).GetProperty("id").GetInt32();
        async Task<int> GenericAsync(string name, int stock, int sold, decimal cost = 2)
        {
            var id = await ApiCreateProductAsync(name, price: 10, stock: stock, cost: cost);
            await ApiPutAsync($"/api/products/{id}/details", new { details = new { name, productCategoryId = category } });
            if (sold > 0) await SellAsync(id, sold);
            return id;
        }
        await GenericAsync("Losartan 50mg (Angel)", stock: 20, sold: 20, cost: 3.5m);
        var natrasol = await GenericAsync("Losartan 50mg. (Natrasol)", stock: 45, sold: 40); // 5 left of both, 60 sold
        await GenericAsync("Losartan 100mg (Natrazol)", stock: 200, sold: 30);
        await GenericAsync("Amlodipine 5mg (Hemlob)", stock: 10, sold: 10); // sold out, but there is plenty of the other
        var norvatrol = await GenericAsync("Amlodipine 5mg Tab (Norvatrol)", stock: 90, sold: 0);

        await GotoAppAsync("");
        await ExpectTextAsync(StockWatch, "0 sold out in the last 3 months, 1 running low");
        await ExpectCountAsync(Watched, 1);
        await Assertions.Expect(Watched).ToHaveTextAsync(new Regex(@"^\s*Losartan 50mg60 sold in 30 days · 2 brands: Natrasol, Angel\s*Low\s*5\s*$"));
        await Page.Locator("#orderLowStock").ClickAsync();
        await ExpectCountAsync(Items, 1);
        await ExpectTextAsync(Items.Locator(".lsd-name"), "Losartan 50mg");
        await ExpectTextAsync(Items, "5 left, 60 sold in 30 days");
        var brands = Items.GetByRole(AriaRole.Radio);
        await ExpectCountAsync(brands, 2);
        await Assertions.Expect(Items.Locator(".lsd-brand-text")).ToHaveTextAsync(new[] { "Natrasol₱2.00", "Angel₱3.50" }); // with what each cost last
        await Assertions.Expect(brands.First).ToBeCheckedAsync(); // sells best
        await ExpectTextAsync(Dialog, "About ₱46.00");
        await Items.GetByText("Angel").ClickAsync();
        await ExpectTextAsync(Dialog, "About ₱80.50");
        await ExpectTextAsync(Items, "23 to order");
        await Page.Locator("#addLowStockItems").ClickAsync();
        await ExpectCountAsync(Lines, 1);
        await ExpectTextAsync(Lines, "Losartan 50mg (Angel)");
        await Page.Locator("#addLowStock").ClickAsync();
        await ExpectTextAsync(Dialog, "Nothing else is running low.");

        // Under another generic name it is an item of its own again.
        await GotoAppAsync($"products/{norvatrol}");
        await Assertions.Expect(Page.GetByLabel("Generic name")).ToHaveValueAsync("Amlodipine 5mg Tab");
        await Assertions.Expect(Page.GetByLabel("Brand", new() { Exact = true })).ToHaveValueAsync("Norvatrol");
        await FillFieldAsync("Generic name", "Amlodipine besylate 5mg");
        await Button("Save changes").ClickAsync();
        await ExpectTextAsync(Page.Locator("body"), "Product saved.");
        var saved = await ApiGetAsync($"/api/products/{norvatrol}");
        Assert.Equal(("Amlodipine besylate 5mg", "Norvatrol"), (saved.GetProperty("genericName").GetString(), saved.GetProperty("brandName").GetString()));
        var low = (await ApiGetAsync("/api/purchase-orders/low-stock")).EnumerateArray().ToDictionary(i => i.GetProperty("productName").GetString()!, i => i.GetProperty("productId").GetInt32());
        Assert.Equal(new[] { "Amlodipine 5mg (Hemlob)", "Losartan 50mg. (Natrasol)" }, low.Keys.Order());
        Assert.Equal(natrasol, low["Losartan 50mg. (Natrasol)"]);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task StaffWhoOrder_SeeWhatRunsLow_ButNotWhatItCosts()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await SellAsync(await ApiCreateProductAsync("Biogesic", price: 10, stock: 40, cost: 7.77m), 40);
        var staff = await ApiCreateStaffAsync("Airin", "Purchase Order List", "Purchase Order Create");
        var cashier = await ApiCreateStaffAsync("Ben", "Create New Sale");

        await Context.ClearCookiesAsync();
        await LoginAsync(staff, StaffPassword);
        await GotoAppAsync("purchase-orders/new");
        await Page.Locator("#addLowStock").ClickAsync();
        await ExpectTextAsync(Item("Biogesic"), "40 sold in the 30 days before");
        await ExpectCountAsync(Dialog.Locator(".lsd-total"), 0);
        await Assertions.Expect(Dialog).Not.ToContainTextAsync("₱");
        var low = Assert.Single((await ApiGetAsync("/api/purchase-orders/low-stock")).EnumerateArray());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, low.GetProperty("unitCost").ValueKind);
        await AssertNoBlazorErrorAsync();

        await Context.ClearCookiesAsync();
        await LoginAsync(cashier, StaffPassword);
        Assert.Equal(403, (await Page.APIRequest.GetAsync("/api/purchase-orders/low-stock")).Status);
    }
}
