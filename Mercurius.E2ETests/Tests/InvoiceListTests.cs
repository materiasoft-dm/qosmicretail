using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

public class InvoiceListTests : BlazorTestBase
{
    public InvoiceListTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    [Fact]
    public async Task InvoicesList_Loads()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("invoices");
        // The grid loads its first page from the API; the empty-state proves the page rendered,
        // a row proves the server round-trip worked too.
        await Page.Locator("article.content .mud-table").WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });
        await Page.Locator("article.content").Locator("visible=true").First.WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });

        var content = await Page.ContentAsync();
        Assert.DoesNotContain("error occurred while processing your request", content, StringComparison.OrdinalIgnoreCase);
        await AssertNoBlazorErrorAsync();
    }

    // The list shows one date range at a time, today by default, filtered by the server.
    [Fact]
    public async Task InvoicesList_DefaultsToToday_AndFiltersByDateRange()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync(); // other tests record sales in the past
        var productName = await CreateTestProductAsync("E2E Range Product");

        // Ring up a sale today.
        await GotoAppAsync("sell");
        await Page.Locator("#sellSearch").FillAsync(productName);
        var tile = Page.Locator(".mud-card").Filter(new LocatorFilterOptions { HasTextString = productName }).First;
        await Assertions.Expect(tile).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await tile.ClickAsync();
        var charge = Page.Locator("article.content button").Filter(new LocatorFilterOptions { HasTextString = "Charge" }).First;
        await Assertions.Expect(charge).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = UiTimeoutMs });
        await charge.ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Charge Card" }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        // The browser's own "today" (the pickers and the server's range both use it).
        var today = await Page.EvaluateAsync<string>(
            "() => { const d = new Date(); return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0'); }");
        var yesterday = DateTime.ParseExact(today, "yyyy-MM-dd", null).AddDays(-1).ToString("yyyy-MM-dd");

        // Both pickers start on today, and today's sale is listed.
        await GotoAppAsync("invoices");
        await Assertions.Expect(Page.GetByLabel("From", new PageGetByLabelOptions { Exact = true })).ToHaveValueAsync(today, new LocatorAssertionsToHaveValueOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByLabel("To", new PageGetByLabelOptions { Exact = true })).ToHaveValueAsync(today);
        await Assertions.Expect(FirstRow).ToContainTextAsync("Completed", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        // The row lists what was sold, and searching by an item's name finds the sale.
        await Assertions.Expect(FirstRow.Locator("[data-testid=invoice-items]")).ToContainTextAsync($"1 × {productName}");
        await Page.GetByLabel("Search by invoice # or customer...").FillAsync(productName);
        await Assertions.Expect(Page.Locator(".mud-table-body tr.mud-table-row")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Page.GetByLabel("Search by invoice # or customer...").FillAsync("");

        // A range that ends yesterday doesn't include it.
        await GotoAppAsync($"invoices?from={yesterday}&to={yesterday}");
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync($"No invoices on {yesterday}",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        // "Today" brings it back.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Today" }).ClickAsync();
        await Assertions.Expect(FirstRow).ToContainTextAsync("Completed", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // The server does the filtering: both ends are inclusive days in the caller's time zone.
        var offset = await Page.EvaluateAsync<int>("() => -new Date().getTimezoneOffset()");
        async Task<int> TotalAsync(string from, string to) =>
            (await (await Context.APIRequest.GetAsync($"/api/invoice-list?from={from}&to={to}&utcOffsetMinutes={offset}")).JsonAsync())!
                .Value.GetProperty("total").GetInt32();
        Assert.True(await TotalAsync(today, today) >= 1);
        Assert.True(await TotalAsync(yesterday, today) >= 1);
        Assert.Equal(0, await TotalAsync(yesterday, yesterday));

        // Phones: each invoice is a card (table cells hidden); the sort select reorders; tapping opens the invoice.
        await Page.SetViewportSizeAsync(390, 844);
        var card = Page.Locator("[data-testid=invoice-card]").First;
        await Assertions.Expect(card).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(card).ToContainTextAsync("Completed");
        await Assertions.Expect(card.Locator("[data-testid=invoice-card-items]")).ToBeVisibleAsync();
        await Assertions.Expect(Page.Locator(".inv-col").First).ToBeHiddenAsync();
        await Page.Locator(".inv-sort-wrap .inv-sort").ClickAsync();
        await Page.Locator(".mud-popover-open .mud-list-item").Filter(new LocatorFilterOptions { HasTextString = "Highest amount" }).First.ClickAsync();
        await Assertions.Expect(card).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await card.ClickAsync();
        await Page.WaitForURLAsync(new System.Text.RegularExpressions.Regex(@"/invoices/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }
}
