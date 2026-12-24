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
    private ILocator Lines => Page.Locator(".po-line");

    private async Task SellAsync(int product, int quantity) => await ApiPostAsync("/api/sales/offline-sync", new
    {
        syncId = Guid.NewGuid(), createdAtUtc = DateTime.UtcNow.AddDays(-1), paymentMethod = "Cash", amountReceived = quantity * 10m, items = new[] { new { productId = product, quantity, unitPrice = 10m } }
    });

    [Fact]
    public async Task WhatRunsLow_GoesOnADraft_AndIsThenNoLongerListed()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiCreateSupplierAsync("Zuellig");
        var biogesic = await ApiCreateProductAsync("Biogesic", price: 10, stock: 40, cost: 4);
        var neozep = await ApiCreateProductAsync("Neozep", price: 10, stock: 30, cost: 6);
        await ApiCreateProductAsync("Never sold", stock: 1);
        await SellAsync(biogesic, 37); // 3 left, enough for two days
        await SellAsync(neozep, 30); // none left

        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync("");
        await Page.Locator("#orderLowStock").ClickAsync();
        await ExpectCountAsync(Dialog.Locator(".lsd-list li"), 2);
        await ExpectTextAsync(Item("Neozep"), "None left, 30 sold in 30 days");
        await ExpectTextAsync(Item("Neozep"), "14 to order");
        await ExpectTextAsync(Item("Biogesic"), "15 to order"); // 37 a month for two weeks is 17.3, less the 3 left
        await ExpectTextAsync(Dialog.Locator(".lsd-total"), "₱144.00"); // 14 x 6 + 15 x 4
        await Item("Neozep").GetByRole(AriaRole.Checkbox).ClickAsync();
        await Dialog.Locator(".mud-chip").GetByText("1 month").ClickAsync();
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
        await ExpectCountAsync(Dialog.Locator(".lsd-list li"), 1);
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
        await ExpectTextAsync(Item("Biogesic"), "None left, 40 sold in 30 days");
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
