using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

/// <summary>
/// Settings → Discounts (add a percentage or fixed-amount discount, edit it, switch it off), and giving them on
/// the Sell page: the discounted amounts must follow the sale to the invoice, reports, printout and refund.
/// </summary>
public class DiscountTests : BlazorTestBase
{
    public DiscountTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Dialog => Page.Locator(".mud-dialog");
    private ILocator Row(string name) => Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = name });

    private async Task SaveAsync() =>
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save" }).ClickAsync();

    private async Task ExpectClosedAsync() =>
        await Assertions.Expect(Dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

    private async Task OpenAddAsync()
    {
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add Discount" }).ClickAsync();
        await Assertions.Expect(Dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
    }

    [Fact]
    public async Task Discounts_AddPercentageAndFixedAmount_ThenEditAndDeactivate()
    {
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var senior = $"Senior {stamp}";
        var promo = $"Promo {stamp}";
        await LoginAsAdminAsync();

        await GotoAppAsync("settings");
        await Page.Locator("article.content a[href='discounts']").First.ClickAsync();
        await Page.WaitForURLAsync("**/discounts");

        // Percentage is the default; over 100% is refused.
        await OpenAddAsync();
        await FillFieldAsync(Dialog.GetByLabel("Name"), senior);
        await FillFieldAsync(Dialog.GetByLabel("Percent off"), "120");
        await SaveAsync();
        await Assertions.Expect(Dialog).ToContainTextAsync("can't be more than 100");
        await FillFieldAsync(Dialog.GetByLabel("Percent off"), "20");
        await SaveAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Row(senior)).ToContainTextAsync("Percentage");
        await Assertions.Expect(Row(senior)).ToContainTextAsync("20%");

        // Fixed amount; the same name twice is refused.
        await OpenAddAsync();
        await FillFieldAsync(Dialog.GetByLabel("Name"), senior.ToUpperInvariant());
        await Dialog.GetByText("Fixed amount").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("Amount off"), "50.50");
        await SaveAsync();
        await Assertions.Expect(Dialog).ToContainTextAsync("already a discount with this name");
        await FillFieldAsync(Dialog.GetByLabel("Name"), promo);
        await SaveAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Row(promo)).ToContainTextAsync("Fixed amount");
        await Assertions.Expect(Row(promo)).ToContainTextAsync("₱50.50");

        // Edit: change the type and switch it off.
        await Row(promo).GetByRole(AriaRole.Button).ClickAsync();
        await Assertions.Expect(Dialog.GetByLabel("Amount off")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^50\.50*$"));
        await Dialog.GetByText("Percentage").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("Percent off"), "5");
        await Dialog.Locator(".mud-switch").ClickAsync();
        await SaveAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Row(promo)).ToContainTextAsync("5%");
        await Assertions.Expect(Row(promo)).ToContainTextAsync("Inactive");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Discounts_StaleEdit_IsRefused()
    {
        await LoginAsAdminAsync();
        var name = $"Stale {Guid.NewGuid():N}"[..14];
        var created = await Context.APIRequest.PostAsync("/api/discounts",
            new APIRequestContextOptions { DataObject = new { name, isPercentage = true, value = 10 } });
        Assert.True(created.Ok, await created.TextAsync());
        var json = (await created.JsonAsync())!.Value;
        var url = $"/api/discounts/{json.GetProperty("id").GetInt32()}";
        var edit = new APIRequestContextOptions
        {
            DataObject = new { name, isPercentage = true, value = 15, isActive = true, version = json.GetProperty("version").GetInt32() }
        };
        var first = await Context.APIRequest.PutAsync(url, edit);
        Assert.True(first.Ok, await first.TextAsync());
        Assert.Equal(409, (await Context.APIRequest.PutAsync(url, edit)).Status);
    }

    private async Task<int> AddDiscountAsync(string name, bool isPercentage, decimal value)
    {
        var response = await Context.APIRequest.PostAsync("/api/discounts", new APIRequestContextOptions { DataObject = new { name, isPercentage, value } });
        Assert.True(response.Ok, await response.TextAsync());
        return (await response.JsonAsync())!.Value.GetProperty("id").GetInt32();
    }

    private ILocator Charge => Page.Locator("article.content button").Filter(new LocatorFilterOptions { HasTextString = "Charge" }).First;

    private async Task AddToTicketAsync(string productName)
    {
        await Page.Locator("#sellSearch").FillAsync(productName);
        await Page.WaitForTimeoutAsync(600);
        var tile = Page.Locator(".mud-card").Filter(new LocatorFilterOptions { HasTextString = productName }).First;
        await tile.ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".ticket-line").Filter(new LocatorFilterOptions { HasTextString = productName })).ToBeVisibleAsync();
    }

    private async Task GiveDiscountAsync(string label, params string[] onlyItems)
    {
        await Page.GetByTestId("add-discount").ClickAsync();
        await Assertions.Expect(Dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Dialog.GetByText(label, new LocatorGetByTextOptions { Exact = true }).ClickAsync();
        if (onlyItems.Length > 0)
        {
            await Dialog.GetByText("Chosen items").ClickAsync();
            foreach (var item in onlyItems) await Dialog.GetByTestId("ticket-discount-items").GetByText(item).ClickAsync();
        }
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Apply" }).ClickAsync();
        await ExpectClosedAsync();
    }

    private async Task<ILocator> PrintReceiptAsync(ILocator button)
    {
        var popup = await Page.RunAndWaitForPopupAsync(() => button.ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs }));
        return popup.Locator("body");
    }

    private async Task<decimal> TodaysNetSalesAsync()
    {
        var response = await Context.APIRequest.GetAsync("/api/dashboard/day?utcOffsetMinutes=0");
        Assert.True(response.Ok, await response.TextAsync());
        return (await response.JsonAsync())!.Value.GetProperty("day").GetProperty("netSales").GetDecimal();
    }

    [Fact]
    public async Task Sell_WithDiscounts_ShowsOnTheTicketInvoiceReportsPrintoutAndRefund()
    {
        await LoginAsAdminAsync();
        var stamp = Guid.NewGuid().ToString("N")[..6];
        await AddDiscountAsync($"Senior {stamp}", true, 20);
        await AddDiscountAsync($"Promo {stamp}", false, 3);
        var senior = $"Senior {stamp} (20%)";
        var promo = $"Promo {stamp} (₱3.00)";
        var amlodipine = await CreateTestProductAsync("Amlodipine");  // ₱10 each
        var productId = int.Parse(Page.Url.Split('/')[^1]);
        var vitaminC = await CreateTestProductAsync("Vitamin C");
        var salesBefore = await TodaysNetSalesAsync();

        await GotoAppAsync("sell");
        await AddToTicketAsync(amlodipine);
        await GiveDiscountAsync(senior);
        await Assertions.Expect(Charge).ToContainTextAsync("₱8.00");
        // Added after a whole-sale discount: it gets it too.
        await Page.GetByLabel("Increase quantity").First.ClickAsync();
        await AddToTicketAsync(vitaminC);
        await Assertions.Expect(Charge).ToContainTextAsync("₱24.00");
        // Its own discount replaces the whole sale's on that item only: 20 − 4 + 10 − 3.
        await GiveDiscountAsync(promo, vitaminC);
        await Assertions.Expect(Charge).ToContainTextAsync("₱23.00");
        await Assertions.Expect(Page.GetByTestId("ticket-subtotal")).ToHaveTextAsync("₱30.00");
        await Assertions.Expect(Page.GetByTestId("ticket-discount")).ToHaveCountAsync(2);
        await Charge.ClickAsync();
        await Assertions.Expect(Dialog.GetByTestId("payment-discount")).ToContainTextAsync("₱7.00");
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Charge Card" }).ClickAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Page.GetByTestId("ticket-discount")).ToHaveCountAsync(0);

        // Dashboard and Invoices list.
        Assert.Equal(salesBefore + 23m, await TodaysNetSalesAsync());
        await GotoAppAsync("invoices");
        await SearchAsync("Search", amlodipine);
        await Assertions.Expect(FirstRow.Locator("td[data-label='Total']")).ToHaveTextAsync("₱23.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });

        // Item sales report, on screen and printed.
        await GotoAppAsync($"reports/item-sales?productId={productId}");
        var row = Page.Locator("#itemSalesTable tbody tr").First;
        await Assertions.Expect(row).ToContainTextAsync("₱16.00", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(row).ToContainTextAsync($"−₱4.00 {senior}");
        await Context.AddInitScriptAsync("window.print = () => {}");
        var printout = await Page.RunAndWaitForPopupAsync(() => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Print" }).ClickAsync());
        await Assertions.Expect(printout.Locator("tbody tr").First).ToContainTextAsync("16.00");
        await Assertions.Expect(printout.Locator("tbody tr").First).ToContainTextAsync(senior);
        if (!printout.IsClosed) await printout.CloseAsync();

        // Invoice, then a refund gives back the discounted price.
        await row.GetByRole(AriaRole.Link).First.ClickAsync();
        var summary = Page.GetByTestId("invoice-summary");
        await Assertions.Expect(summary).ToContainTextAsync($"{senior}−₱4.00", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(summary).ToContainTextAsync($"{promo}−₱3.00");
        await Assertions.Expect(Page.GetByTestId("invoice-total")).ToHaveTextAsync("₱23.00");
        var reason = await Context.APIRequest.PostAsync("/api/refund-reasons", new APIRequestContextOptions { DataObject = new { name = $"Returned {stamp}" } });
        var detail = (await (await Context.APIRequest.GetAsync($"/api/invoice-list/{Page.Url.Split('/')[^1]}")).JsonAsync())!.Value;
        var line = detail.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productName").GetString() == amlodipine);
        var refund = await Context.APIRequest.PostAsync("/api/invoice-list/refund", new APIRequestContextOptions
        {
            DataObject = new
            {
                invoiceItemId = line.GetProperty("invoiceItemId").GetInt32(), quantity = 1, restock = true,
                refundReasonId = (await reason.JsonAsync())!.Value.GetProperty("id").GetInt32()
            }
        });
        Assert.True(refund.Ok, await refund.TextAsync());
        await Page.ReloadAsync();
        await Assertions.Expect(summary).ToContainTextAsync("Refunded−₱8.00", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        Assert.Equal(salesBefore + 15m, await TodaysNetSalesAsync());
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Tax_ShowsTheVatInsideSales_OnReportsAndPrintout_UntilSwitchedOff()
    {
        await LoginAsAdminAsync();
        var name = $"Suki {Guid.NewGuid():N}"[..12];
        await AddDiscountAsync(name, true, 20);
        var product = await CreateTestProductAsync("E2E Vat");
        var productId = int.Parse(Page.Url.Split('/')[^1]);
        await GotoAppAsync("sell");
        await AddToTicketAsync(product);
        await GiveDiscountAsync($"{name} (20%)");
        await Charge.ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Charge Card" }).ClickAsync();
        await ExpectClosedAsync();

        // ₱8 was charged after the discount: 8 × 12 / 112 = ₱0.86. First on the customer's receipt, from the till...
        await Context.AddInitScriptAsync("window.print = () => {}");
        var receipt = await PrintReceiptAsync(Page.GetByTestId("last-sale").GetByRole(AriaRole.Button));
        await Assertions.Expect(receipt).ToContainTextAsync("No.INV-");
        await Assertions.Expect(receipt).ToContainTextAsync($"{product}1 x ₱10.00₱10.00{name} (20%)-₱2.00");
        await Assertions.Expect(receipt).ToContainTextAsync("Subtotal₱10.00Discount-₱2.00TOTAL₱8.00Card₱8.00");
        await Assertions.Expect(receipt).ToContainTextAsync("Sales without VAT₱7.14VAT (12%) included₱0.86");
        await receipt.Page.CloseAsync();

        // ...then on the reports.
        await GotoAppAsync($"reports/item-sales?productId={productId}");
        var slow = new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs };
        var vatTile = Page.Locator("#itemSalesSummary .rep-tile").Filter(new LocatorFilterOptions { HasTextString = "VAT (12%) included" });
        await Assertions.Expect(vatTile).ToContainTextAsync("₱0.86", slow);
        await Assertions.Expect(vatTile).ToContainTextAsync("₱7.14 without VAT");
        await Assertions.Expect(Page.Locator("#itemSalesTable td[data-label='VAT (12%)']")).ToHaveTextAsync("₱0.86");
        var printout = await Page.RunAndWaitForPopupAsync(() => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Print" }).ClickAsync());
        await Assertions.Expect(printout.Locator("body")).ToContainTextAsync("VAT (12%)");
        await Assertions.Expect(printout.Locator("tbody tr").First).ToContainTextAsync("0.867.14");
        if (!printout.IsClosed) await printout.CloseAsync();
        await GotoAppAsync("reports/top-items");
        await Assertions.Expect(Page.Locator("#topItemsTable tr").Filter(new LocatorFilterOptions { HasTextString = product })
            .Locator("td[data-label='VAT (12%)']")).ToHaveTextAsync("₱0.86", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });

        try
        {
            await GotoAppAsync("settings");
            await Page.Locator("article.content a[href='tax']").First.ClickAsync();
            await Page.WaitForURLAsync("**/tax");
            await Page.Locator(".mud-switch").ClickAsync();
            await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save" }).ClickAsync();
            await Assertions.Expect(Page.Locator(".mud-snackbar")).ToContainTextAsync("saved", slow);
            await GotoAppAsync($"reports/item-sales?productId={productId}");
            await Assertions.Expect(Page.Locator("#itemSalesSummary")).ToContainTextAsync("₱8.00", slow);
            await Assertions.Expect(Page.Locator("article.content")).Not.ToContainTextAsync("VAT (");

            // The invoice's own receipt, now without VAT.
            await Page.Locator("#itemSalesTable tbody tr").First.GetByRole(AriaRole.Link).First.ClickAsync();
            var reprint = await PrintReceiptAsync(Page.GetByTestId("print-receipt"));
            await Assertions.Expect(reprint).ToContainTextAsync("Discount-₱2.00TOTAL₱8.00Card₱8.00Thank you!");
            await Assertions.Expect(reprint).Not.ToContainTextAsync("VAT");
            await reprint.Page.CloseAsync();
        }
        finally
        {
            // The database is shared by every test.
            await Context.APIRequest.PutAsync("/api/admin/tax", new APIRequestContextOptions { DataObject = new { vatRate = 12, showVat = true } });
        }
        var refused = await Context.APIRequest.PutAsync("/api/admin/tax", new APIRequestContextOptions { DataObject = new { vatRate = 120, showVat = true } });
        Assert.Equal(400, refused.Status);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Sell_DiscountSwitchedOffMeanwhile_TicketIsUpdatedBeforeCharging()
    {
        await LoginAsAdminAsync();
        var name = $"Flash {Guid.NewGuid():N}"[..12];
        var id = await AddDiscountAsync(name, true, 50);
        var product = await CreateTestProductAsync("E2E Flash");
        await GotoAppAsync("sell");
        await AddToTicketAsync(product);
        await GiveDiscountAsync($"{name} (50%)");
        await Assertions.Expect(Charge).ToContainTextAsync("₱5.00");

        var off = await Context.APIRequest.PutAsync($"/api/discounts/{id}",
            new APIRequestContextOptions { DataObject = new { name, isPercentage = true, value = 50, isActive = false, version = 0 } });
        Assert.True(off.Ok, await off.TextAsync());

        await Charge.ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Charge Card" }).ClickAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Charge).ToContainTextAsync("₱10.00");
        await Assertions.Expect(Page.GetByTestId("ticket-discount")).ToHaveCountAsync(0);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>With no connection the saved discount list still works, and the sale arrives with its discount.</summary>
    [Fact]
    public async Task Sell_Offline_DiscountIsKeptWhenTheSaleIsSent()
    {
        await LoginAsAdminAsync();
        await Context.AddInitScriptAsync("window.print = () => {}");
        var name = $"Offline {Guid.NewGuid():N}"[..14];
        await AddDiscountAsync(name, true, 20);
        var product = await CreateTestProductAsync("E2E Offline Discount");
        await GotoAppAsync("sell");
        await Page.WaitForFunctionAsync("() => navigator.serviceWorker && navigator.serviceWorker.controller !== null");
        await Page.ReloadAsync();
        await WaitForInteractiveAsync();
        async Task WaitUntilAsync(string check)
        {
            for (var i = 0; i < 60 && !await Page.EvaluateAsync<bool>(check); i++) await Page.WaitForTimeoutAsync(500);
            Assert.True(await Page.EvaluateAsync<bool>(check), check);
        }
        await WaitUntilAsync($"async () => (await window.mercuriusOfflineStore.getAllProducts()).some(p => p.name === '{product}')");
        await WaitUntilAsync("async () => !!(await (await caches.open('mercurius-pages')).match('/sell'))");
        await WaitUntilAsync($$"""
            async () => {
                for (const cacheName of await caches.keys()) {
                    const hit = await (await caches.open(cacheName)).match('/api/sales/discounts');
                    if (hit && (await hit.text()).includes('{{name}}')) return true;
                }
                return false;
            }
            """);

        await Context.SetOfflineAsync(true);
        await Page.ReloadAsync();
        await WaitForInteractiveAsync();
        await AddToTicketAsync(product);
        await GiveDiscountAsync($"{name} (20%)");
        await Assertions.Expect(Charge).ToContainTextAsync("₱8.00");
        await Charge.ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Charge Card" }).ClickAsync();
        await Assertions.Expect(Dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30000 });

        // The receipt prints without a connection; the number comes once the sale is sent.
        var receipt = await PrintReceiptAsync(Page.GetByTestId("last-sale").GetByRole(AriaRole.Button));
        await Assertions.Expect(receipt).ToContainTextAsync("No.Given once online");
        await Assertions.Expect(receipt).ToContainTextAsync("TOTAL₱8.00Card₱8.00");
        await receipt.Page.CloseAsync();

        await Context.SetOfflineAsync(false);
        await Assertions.Expect(Page.Locator("#syncIndicator")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 60000 });
        await GotoAppAsync("invoices");
        await SearchAsync("Search", product);
        await Assertions.Expect(FirstRow.Locator("td[data-label='Total']")).ToHaveTextAsync("₱8.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await FirstRow.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "View" }).ClickAsync();
        await Assertions.Expect(Page.GetByTestId("invoice-summary")).ToContainTextAsync($"{name} (20%)−₱2.00", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }
}
