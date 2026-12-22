using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// GCash: a starting balance and a fee table, then a cash-in, a cash-out and a GCash sale rung up on the Sell
/// page, an owner withdrawal, and the end-of-day check. Only the fees count as sales, and an entry made offline
/// is sent later. Amounts are compared with what was there before, since the tests share a database.
/// </summary>
public class GCashTests : BlazorTestBase
{
    public GCashTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static string? ShotDir => Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");
    private ILocator Dialog => Page.Locator(".mud-dialog");
    private static readonly LocatorAssertionsToContainTextOptions Slow = new() { Timeout = UiTimeoutMs };

    private async Task ShotAsync(string name)
    {
        if (string.IsNullOrEmpty(ShotDir)) return;
        await Page.WaitForTimeoutAsync(600);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, name + ".png") });
    }

    private async Task<int> CreateItemAsync(string name, int kind)
    {
        var response = await Context.APIRequest.PostAsync("/api/products",
            new APIRequestContextOptions { DataObject = new { name, productCode = name, gCashKind = kind } });
        Assert.True(response.Ok, await response.TextAsync());
        return (await response.JsonAsync())!.Value.GetProperty("id").GetInt32();
    }

    private async Task<JsonElement> GetAsync(string url) => (await (await Context.APIRequest.GetAsync(url)).JsonAsync())!.Value;
    private async Task<decimal> BalanceAsync() => (await GetAsync("/api/gcash?utcOffsetMinutes=0")).GetProperty("balance").GetDecimal();
    private async Task<decimal> NetSalesAsync() => (await GetAsync("/api/dashboard/day?utcOffsetMinutes=0")).GetProperty("day").GetProperty("netSales").GetDecimal();

    private Task ClickInDialogAsync(string name) =>
        Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = name, Exact = true }).ClickAsync();

    private Task DialogClosedAsync() => Assertions.Expect(Dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

    private async Task PickAsync(string item)
    {
        await Page.Locator("#sellSearch").FillAsync(item);
        await Page.Locator(".sell-card").Filter(new LocatorFilterOptions { HasTextString = item }).ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs });
    }

    private ILocator Charge => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { NameRegex = new("^Charge ₱") });

    [Fact]
    public async Task CashInCashOutSaleAndWithdrawal_TrackTheWallet_AndTheCheckShowsTheDifference()
    {
        await Page.SetViewportSizeAsync(1280, 1000);
        await LoginAsAdminAsync();
        var stamp = Guid.NewGuid().ToString("N")[..5];
        var cashIn = $"GCash Cash-in {stamp}";
        var cashOut = $"GCash Cash-out {stamp}";
        var medicine = await CreateTestProductAsync("E2E GCash Med"); // ₱10
        await CreateItemAsync(cashIn, 1);
        await CreateItemAsync(cashOut, 2);
        await CreateItemAsync($"GCash Fee {stamp}", 3);

        // The starting balance, then the fee table.
        // The wallet's is set in the dialog on the dashboard widget, the drawer's on the page.
        await GotoAppAsync("");
        var gcashOnWidget = Page.GetByTestId("cash-widget-gcash");
        await gcashOnWidget.GetByRole(AriaRole.Button, new() { NameRegex = new("^Set") }).ClickAsync(new() { Timeout = UiTimeoutMs });
        await FillFieldAsync("Balance in the GCash app", "5000");
        await ShotAsync("widget-set-amount");
        await ClickInDialogAsync("Save");
        await Assertions.Expect(gcashOnWidget).ToContainTextAsync("₱5,000.00", Slow);
        await DialogClosedAsync();
        await GotoAppAsync("gcash");
        await Assertions.Expect(Page.GetByTestId("gcash-balance")).ToHaveTextAsync("₱5,000.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await DialogClosedAsync();
        await Page.GetByTestId("drawer-check").ClickAsync();
        await FillFieldAsync("Cash in the drawer", "2000");
        await ClickInDialogAsync("Save");
        await Assertions.Expect(Page.GetByTestId("drawer-balance")).ToHaveTextAsync("₱2,000.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await DialogClosedAsync();
        await Page.GetByTestId("gcash-fees").ClickAsync();
        await Dialog.GetByLabel("Up to").FillAsync("500");
        await Dialog.GetByLabel("Fee", new() { Exact = true }).FillAsync("10");
        await ClickInDialogAsync("Add bracket");
        await Dialog.GetByLabel("Up to").Nth(1).FillAsync("1000");
        await Dialog.GetByLabel("Fee", new() { Exact = true }).Nth(1).FillAsync("15");
        await Page.Keyboard.PressAsync("Tab");
        await ShotAsync("fees");
        await ClickInDialogAsync("Save fees");
        await DialogClosedAsync();
        var salesBefore = await NetSalesAsync();

        // Cash-in: the fee follows the amount, and only cash can pay for it.
        await GotoAppAsync("sell");
        await PickAsync(cashIn);
        await Dialog.GetByLabel("Amount to send").FillAsync("1000");
        await Assertions.Expect(Dialog.GetByLabel("Fee", new() { Exact = true })).ToHaveValueAsync("15");
        await Assertions.Expect(Page.GetByTestId("gcash-dialog-total")).ToContainTextAsync("₱1,015.00");
        await ShotAsync("cash-in-amount");
        await ClickInDialogAsync("Put on ticket");
        await DialogClosedAsync();
        await PickAsync(cashOut);
        await Assertions.Expect(Page.Locator(".mud-snackbar")).ToContainTextAsync("one cash-in or cash-out per ticket", Slow);
        await Charge.ClickAsync();
        await Assertions.Expect(Page.GetByTestId("gcash-hint")).ToContainTextAsync("send ₱1,000.00 from GCash", Slow);
        await Assertions.Expect(Dialog.GetByRole(AriaRole.Button, new() { Name = "Charge GCash" })).ToHaveCountAsync(0);
        await ShotAsync("cash-in-pay");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "₱1,015.00" }).ClickAsync();
        await ClickInDialogAsync("Charge Cash");
        await DialogClosedAsync();
        Assert.Equal(4000, await BalanceAsync());

        // Cash-out: paid by GCash only.
        await PickAsync(cashOut);
        await Dialog.GetByLabel("Cash to give").FillAsync("500");
        await ClickInDialogAsync("Put on ticket");
        await DialogClosedAsync();
        await Charge.ClickAsync();
        await Assertions.Expect(Page.GetByTestId("gcash-hint")).ToContainTextAsync("hand over ₱500.00", Slow);
        await Assertions.Expect(Dialog.GetByRole(AriaRole.Button, new() { Name = "Charge Cash" })).ToHaveCountAsync(0);
        await ClickInDialogAsync("Charge GCash");
        await DialogClosedAsync();
        Assert.Equal(4510, await BalanceAsync());

        // An ordinary sale can be paid by cash or GCash.
        await PickAsync(medicine);
        await Charge.ClickAsync();
        await Assertions.Expect(Dialog.GetByRole(AriaRole.Button, new() { Name = "Charge Cash" })).ToBeVisibleAsync(new() { Timeout = UiTimeoutMs });
        await ShotAsync("pay-choice");
        await ClickInDialogAsync("Charge GCash");
        await DialogClosedAsync();
        Assert.Equal(4520, await BalanceAsync());

        // Only the fees and the medicine are sales.
        Assert.Equal(salesBefore + 15 + 10 + 10, await NetSalesAsync());

        // An owner withdrawal needs a name.
        await GotoAppAsync("gcash");
        await Page.GetByTestId("gcash-money").ClickAsync();
        await Dialog.GetByText("Owner withdrawal").ClickAsync();
        await FillFieldAsync("Amount", "300");
        await ClickInDialogAsync("Save");
        await Assertions.Expect(Dialog).ToContainTextAsync("Say who took it", Slow);
        await FillFieldAsync("Who took it, and note", "Owner, groceries");
        await ShotAsync("withdrawal");
        await ClickInDialogAsync("Save");
        await Assertions.Expect(Page.GetByTestId("gcash-balance")).ToHaveTextAsync("₱4,220.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await DialogClosedAsync();
        await Assertions.Expect(Page.GetByTestId("gcash-fees-earned")).ToContainTextAsync("₱25.00");
        await ShotAsync("desktop-gcash");

        // 2,000 + 1,015 - 500 in the drawer; the dashboard shows both.
        await Assertions.Expect(Page.GetByTestId("drawer-balance")).ToHaveTextAsync("₱2,515.00");
        await GotoAppAsync("");
        await Assertions.Expect(Page.GetByTestId("cash-widget-drawer")).ToContainTextAsync("₱2,515.00", Slow);
        await Assertions.Expect(Page.GetByTestId("cash-widget-gcash")).ToContainTextAsync("₱4,220.00");
        if (!string.IsNullOrEmpty(ShotDir)) await Page.Locator("[data-widget='CashWidget']").ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "widget.png") });
        await GotoAppAsync("gcash");

        // Closing: the app shows 20 less.
        await Page.GetByTestId("gcash-check").ClickAsync();
        await Dialog.GetByLabel("Balance in the GCash app").FillAsync("4200");
        await Assertions.Expect(Page.GetByTestId("gcash-difference")).ToContainTextAsync("₱20.00 short", Slow);
        await ShotAsync("check");
        await ClickInDialogAsync("Save");
        await Assertions.Expect(Page.GetByTestId("gcash-balance")).ToHaveTextAsync("₱4,200.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByTestId("gcash-move").First).ToContainTextAsync("₱20.00 short");
        await DialogClosedAsync();

        // The owner tops up GCash with cash from the drawer, then takes it off again as a mistake.
        await Page.GetByTestId("gcash-money").ClickAsync();
        await Dialog.GetByText("Owner top-up").ClickAsync();
        await Dialog.GetByText("The cash drawer (goes down").ClickAsync();
        await FillFieldAsync("Amount", "400");
        await FillFieldAsync("Who added it, and note", "Owner");
        await ShotAsync("top-up");
        await ClickInDialogAsync("Save");
        await Assertions.Expect(Page.GetByTestId("gcash-balance")).ToHaveTextAsync("₱4,600.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByTestId("drawer-balance")).ToHaveTextAsync("₱2,115.00");
        await DialogClosedAsync();
        await ShotAsync("desktop-after-top-up");
        await Page.GetByTestId("gcash-move").First.GetByLabel("Cancel this entry").ClickAsync();
        await ClickInDialogAsync("Cancel entry");
        await Assertions.Expect(Page.GetByTestId("drawer-balance")).ToHaveTextAsync("₱2,515.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByTestId("gcash-move").First).ToContainTextAsync("Cancelled by");
        await DialogClosedAsync();

        // On a phone nothing is wider than the screen.
        await Page.SetViewportSizeAsync(390, 844);
        await ShotAsync("phone-gcash");
        Assert.True(await Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"));

        // Offline: a withdrawal is kept on the device and counted once the connection is back.
        await Context.SetOfflineAsync(true);
        await Page.GetByTestId("gcash-money").ClickAsync();
        await Dialog.GetByText("Owner withdrawal").ClickAsync();
        await FillFieldAsync("Amount", "100");
        await FillFieldAsync("Who took it, and note", "Owner, offline");
        await ClickInDialogAsync("Save");
        await DialogClosedAsync();
        await Context.SetOfflineAsync(false);
        for (var i = 0; i < 60 && await BalanceAsync() != 4100; i++) await Page.WaitForTimeoutAsync(1000);
        Assert.Equal(4100, await BalanceAsync());

        // Staff can count, but the balance stays: only a role with the permission sets it.
        await StaffSignInAsync(stamp);
        await GotoAppAsync("gcash");
        await Assertions.Expect(Page.GetByTestId("gcash-balance")).ToHaveTextAsync("₱4,100.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Page.GetByTestId("gcash-check").ClickAsync();
        await FillFieldAsync("Balance in the GCash app", "4000");
        await Assertions.Expect(Dialog).ToContainTextAsync("on record for the administrator", Slow);
        await ClickInDialogAsync("Save");
        await DialogClosedAsync();
        await Assertions.Expect(Page.GetByTestId("gcash-move").First).ToContainTextAsync("₱100.00 short", Slow);
        await Assertions.Expect(Page.GetByTestId("gcash-balance")).ToHaveTextAsync("₱4,100.00");
        await ShotAsync("phone-staff");
        // They record cash taken from the drawer to the bank, but no GCash money.
        await Assertions.Expect(Page.GetByTestId("gcash-money")).ToHaveCountAsync(0);
        await Page.GetByTestId("drawer-money").ClickAsync();
        await Assertions.Expect(Dialog.GetByText("Owner top-up")).ToHaveCountAsync(0);
        await FillFieldAsync("Amount", "500");
        await ShotAsync("phone-staff-deposit");
        await ClickInDialogAsync("Save");
        await Assertions.Expect(Page.GetByTestId("drawer-balance")).ToHaveTextAsync("₱2,015.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await DialogClosedAsync();
        // Not even their own entry can be taken off, and it is on the list of bank deposits.
        await Assertions.Expect(Page.GetByLabel("Cancel this entry")).ToHaveCountAsync(0);
        var deposit = (await GetAsync("/api/gcash?utcOffsetMinutes=0")).GetProperty("movements").EnumerateArray().First(m => m.GetProperty("type").GetString() == "BankDeposit");
        Assert.Equal(403, (await Context.APIRequest.DeleteAsync($"/api/gcash/entries/{deposit.GetProperty("entryId").GetInt32()}")).Status);
        await GotoAppAsync("gcash/deposits");
        await Assertions.Expect(Page.GetByTestId("deposits-total")).ToContainTextAsync("₱500.00", Slow);
        await Assertions.Expect(Page.GetByTestId("deposit-row")).ToContainTextAsync("Staff Tester");
        await ShotAsync("phone-deposits");
        var refused = await Context.APIRequest.PostAsync("/api/gcash/entries",
            new APIRequestContextOptions { DataObject = new { syncId = Guid.NewGuid(), account = "GCash", kind = "Check", amount = 1 } });
        Assert.Equal(403, refused.Status);
        await GotoAppAsync("");
        await Assertions.Expect(Page.GetByTestId("cash-widget-gcash")).ToContainTextAsync("₱4,100.00", Slow);
        await Assertions.Expect(Page.GetByTestId("cash-widget").GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task DashboardWidget_SetsBothAmounts_ShowsStaffTheBalancesOnly_AndComesBackAfterHiding()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");
        var widget = Page.Locator("[data-widget='CashWidget']");
        foreach (var (id, field, amount, shown) in new[]
                 {
                     ("cash-widget-drawer", "Cash in the drawer", "8000", "₱8,000.00"), ("cash-widget-gcash", "Balance in the GCash app", "12500.50", "₱12,500.50")
                 })
        {
            await widget.GetByTestId(id).GetByRole(AriaRole.Button, new() { NameRegex = new("^Set") }).ClickAsync(new() { Timeout = UiTimeoutMs });
            await FillFieldAsync(field, amount);
            await ClickInDialogAsync("Save");
            await DialogClosedAsync();
            await Assertions.Expect(widget.GetByTestId(id)).ToContainTextAsync(shown, Slow);
        }

        // Money recorded on the page shows on the widget.
        var added = await Context.APIRequest.PostAsync("/api/gcash/entries", new APIRequestContextOptions
        {
            DataObject = new { syncId = Guid.NewGuid(), account = "Drawer", kind = "BankDeposit", amount = 3000 }
        });
        Assert.True(added.Ok, await added.TextAsync());
        await GotoAppAsync("");
        await Assertions.Expect(widget.GetByTestId("cash-widget-drawer")).ToContainTextAsync("₱5,000.00", Slow);
        await WidgetShotsAsync(widget, "admin");

        // Hidden, then added back.
        await Page.Locator("#customizeDashboard").ClickAsync();
        await widget.GetByRole(AriaRole.Button, new() { Name = "Hide" }).ClickAsync();
        await Assertions.Expect(widget).ToHaveCountAsync(0);
        await Page.Locator("#addWidget").ClickAsync();
        var option = Dialog.Locator("[data-widget-option='CashWidget']");
        await Assertions.Expect(option).ToContainTextAsync("₱5,000.00", Slow);
        await option.ScrollIntoViewIfNeededAsync();
        await ShotAsync("widget-add-back");
        await option.GetByRole(AriaRole.Button, new() { Name = "Add Cash and GCash" }).ClickAsync();
        await DialogClosedAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save layout" }).ClickAsync();
        await GotoAppAsync("");
        await Assertions.Expect(widget.GetByTestId("cash-widget-gcash")).ToContainTextAsync("₱12,500.50", Slow);

        // Staff see the balances without the shortcut; the link opens the page.
        await StaffSignInAsync(Guid.NewGuid().ToString("N")[..5]);
        await GotoAppAsync("");
        await Assertions.Expect(widget.GetByTestId("cash-widget-drawer")).ToContainTextAsync("₱5,000.00", Slow);
        await Assertions.Expect(widget.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
        await WidgetShotsAsync(widget, "staff");
        await widget.GetByText("Open Cash & GCash").ClickAsync();
        await Assertions.Expect(Page.GetByTestId("drawer-balance")).ToHaveTextAsync("₱5,000.00", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    // The widget on a desktop and on a phone, where nothing may be wider than the screen.
    private async Task WidgetShotsAsync(ILocator widget, string who)
    {
        foreach (var (device, width, height) in new[] { ("phone", 390, 844), ("desktop", 1280, 1000) })
        {
            await Page.SetViewportSizeAsync(width, height);
            await widget.ScrollIntoViewIfNeededAsync();
            Assert.True(await Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"));
            await ShotAsync($"widget-{who}-{device}");
        }
    }

    private async Task StaffSignInAsync(string stamp)
    {
        const string password = "Staff#Pass12";
        var role = await Context.APIRequest.PostAsync("/api/roles",
            new APIRequestContextOptions { DataObject = new { name = $"E2E GCash {stamp}", pages = new[] { "Dashboard Page", "GCash", "Cash Drawer - Withdrawals" } } });
        Assert.True(role.Ok, await role.TextAsync());
        var roleId = (await role.JsonAsync())!.Value.GetProperty("id").GetString();
        var email = $"gcash-{stamp}@example.com";
        var user = await Context.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email, firstName = "Staff", lastName = "Tester", password, roleIds = new[] { roleId }, requirePasswordChange = false }
        });
        Assert.True(user.Ok, await user.TextAsync());
        await Context.ClearCookiesAsync();
        await LoginAsync(email, password);
    }
}
