using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

/// <summary>
/// "Refund whole sale" on the invoice page refunds everything still unrefunded in one go, under one
/// refund number and reason. After a partial refund it becomes "Refund the rest" and refunds only what's
/// left; a fully refunded sale has no button, and the server refuses a stale request (409) or a second one.
/// </summary>
public class RefundWholeSaleTests : BlazorTestBase
{
    public RefundWholeSaleTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private async Task AddToCartAsync(string productName)
    {
        await Page.Locator("#sellSearch").FillAsync(productName);
        await Page.WaitForTimeoutAsync(600);
        var tile = Page.Locator(".mud-card").Filter(new LocatorFilterOptions { HasTextString = productName }).First;
        await Assertions.Expect(tile).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await tile.ClickAsync();
    }

    [Fact]
    public async Task RefundWholeSale_AfterAPartialRefund_RefundsOnlyWhatIsLeft()
    {
        await LoginAsAdminAsync();
        var first = await CreateTestProductAsync("E2E Whole A");
        var second = await CreateTestProductAsync("E2E Whole B");

        var reasonName = $"E2E Whole {Guid.NewGuid():N}"[..20];
        var reasonResponse = await Context.APIRequest.PostAsync("/api/refund-reasons",
            new APIRequestContextOptions { DataObject = new { name = reasonName } });
        Assert.True(reasonResponse.Ok, await reasonResponse.TextAsync());
        var reasonId = (await reasonResponse.JsonAsync())!.Value.GetProperty("id").GetInt32();

        // One sale: two of the first product, one of the second.
        await GotoAppAsync("sell");
        await AddToCartAsync(first);
        await AddToCartAsync(first);
        await AddToCartAsync(second);
        var charge = Page.Locator("article.content button").Filter(new LocatorFilterOptions { HasTextString = "Charge" }).First;
        await Assertions.Expect(charge).ToBeEnabledAsync(new LocatorAssertionsToBeEnabledOptions { Timeout = UiTimeoutMs });
        await charge.ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await Assertions.Expect(dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Charge Card" }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await GotoAppAsync("invoices");
        await Assertions.Expect(FirstRow).ToContainTextAsync("Completed", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await FirstRow.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "View" }).ClickAsync();
        await Page.WaitForURLAsync(new System.Text.RegularExpressions.Regex(@"/invoices/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        var invoiceId = int.Parse(Page.Url.TrimEnd('/').Split('/').Last());
        await Assertions.Expect(Page.GetByTestId("refund-all")).ToHaveTextAsync("Refund whole sale",
            new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });

        // Refund one unit of the first product on its own, the existing per-line way.
        var detail = (await (await Context.APIRequest.GetAsync($"/api/invoice-list/{invoiceId}")).JsonAsync())!.Value;
        var items = detail.GetProperty("items").EnumerateArray().ToList();
        var firstLine = items.Single(i => i.GetProperty("productName").GetString() == first);
        var secondLine = items.Single(i => i.GetProperty("productName").GetString() == second);
        Assert.Equal(2m, firstLine.GetProperty("quantitySold").GetDecimal());
        var partial = await Context.APIRequest.PostAsync("/api/invoice-list/refund", new APIRequestContextOptions
        {
            DataObject = new { invoiceItemId = firstLine.GetProperty("invoiceItemId").GetInt32(), quantity = 1, refundReasonId = reasonId, restock = true }
        });
        Assert.True(partial.Ok, await partial.TextAsync());

        // A request built from the old quantities (both units of the first product) is refused, and refunds nothing.
        var stale = await Context.APIRequest.PostAsync($"/api/invoice-list/{invoiceId}/refund-all", new APIRequestContextOptions
        {
            DataObject = new
            {
                refundReasonId = reasonId, restock = true,
                lines = new[]
                {
                    new { invoiceItemId = firstLine.GetProperty("invoiceItemId").GetInt32(), quantity = 2 },
                    new { invoiceItemId = secondLine.GetProperty("invoiceItemId").GetInt32(), quantity = 1 }
                }
            }
        });
        Assert.Equal(409, stale.Status);

        // The page now offers "Refund the rest": one of each product, nothing more.
        await GotoAppAsync($"invoices/{invoiceId}");
        var button = Page.GetByTestId("refund-all");
        await Assertions.Expect(button).ToHaveTextAsync("Refund the rest", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".inv-pill").Filter(new LocatorFilterOptions { HasTextString = "Partly refunded" })).ToBeVisibleAsync();
        var shot = Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shot))
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(shot, "refund-whole-sale-button.png") });
        await button.ClickAsync();
        await Assertions.Expect(dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        var lines = dialog.GetByTestId("refund-all-line");
        await Assertions.Expect(lines).ToHaveCountAsync(2);
        await Assertions.Expect(lines.Filter(new LocatorFilterOptions { HasTextString = first })).ToContainTextAsync("× 1");
        await Assertions.Expect(lines.Filter(new LocatorFilterOptions { HasTextString = second })).ToContainTextAsync("× 1");

        // A reason is required.
        await dialog.GetByTestId("refund-submit").ClickAsync();
        await Assertions.Expect(dialog).ToContainTextAsync("Select a reason.");

        await dialog.Locator(".mud-select").First.ClickAsync();
        await Page.Locator(".mud-popover-open .mud-list-item").Filter(new LocatorFilterOptions { HasTextString = reasonName }).First.ClickAsync();
        await Assertions.Expect(dialog).Not.ToContainTextAsync("Select a reason.");
        await dialog.GetByLabel("Notes").FillAsync("Customer returned the whole order");
        await dialog.GetByLabel("Notes").PressAsync("Tab");
        await Page.WaitForTimeoutAsync(300);
        if (!string.IsNullOrEmpty(shot))
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(shot, "refund-whole-sale-dialog.png") });

        await dialog.GetByTestId("refund-submit").ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await Assertions.Expect(Page.GetByTestId("invoice-status")).ToHaveTextAsync("Refunded", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByTestId("refund-all")).ToHaveCountAsync(0);
        await Assertions.Expect(Page.GetByTestId("invoice-summary")).ToContainTextAsync("Net sale₱0.00");
        if (!string.IsNullOrEmpty(shot))
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(shot, "refund-whole-sale-after.png"), FullPage = true });

        // The rest went back as one refund (one number for both lines), restocked.
        detail = (await (await Context.APIRequest.GetAsync($"/api/invoice-list/{invoiceId}")).JsonAsync())!.Value;
        var history = detail.GetProperty("refundHistory").EnumerateArray().ToList();
        Assert.Equal(3, history.Count);
        Assert.All(history, h => Assert.True(h.GetProperty("wasRestocked").GetBoolean()));
        var wholeRefund = history.Where(h => h.GetProperty("remarks").GetString() == "Customer returned the whole order").ToList();
        Assert.Equal(2, wholeRefund.Count);
        Assert.Single(wholeRefund.Select(h => h.GetProperty("refundNumber").GetString()).Distinct());
        Assert.All(detail.GetProperty("items").EnumerateArray(),
            i => Assert.Equal(i.GetProperty("quantitySold").GetDecimal(), i.GetProperty("quantityRefunded").GetDecimal()));

        // Nothing left: a second whole-sale refund is refused.
        var again = await Context.APIRequest.PostAsync($"/api/invoice-list/{invoiceId}/refund-all", new APIRequestContextOptions
        {
            DataObject = new { refundReasonId = reasonId, restock = true, lines = Array.Empty<object>() }
        });
        Assert.Equal(400, again.Status);
        await AssertNoBlazorErrorAsync();
    }
}
