using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Things that only go wrong on a phone, whatever the page.</summary>
public class PhoneTests : BlazorTestBase
{
    public PhoneTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    [Theory]
    [InlineData(390, 844)]  // phone: one bar
    [InlineData(820, 1180)] // tablet: the sidebar's bar above this one
    [InlineData(1280, 720)]
    public async Task AccountMenu_ClosesOnAPressAnywhereElse_AndOnEscape(int width, int height)
    {
        await LoginAsAdminAsync();
        await Page.SetViewportSizeAsync(width, height);
        await GotoAppAsync("stock-count");
        var url = Page.Url;
        var panel = Page.Locator("#accountMenuPanel");

        // On the page (over whatever is there, which must not be pressed too), and on the brand at the top left.
        foreach (var (x, y) in new[] { (width / 4, height - 60), (75, 32) })
        {
            await Page.Locator("#userMenu").ClickAsync();
            await Assertions.Expect(panel).ToBeVisibleAsync();
            await Page.Mouse.ClickAsync(x, y);
            await Assertions.Expect(panel).ToHaveCountAsync(0);
            Assert.Equal(url, Page.Url);
        }

        await Page.Locator("#userMenu").ClickAsync();
        await Assertions.Expect(panel).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(panel).ToHaveCountAsync(0);

        // What's in the menu still works.
        await Page.Locator("#userMenu").ClickAsync();
        await panel.GetByText("Account settings").ClickAsync();
        await Page.WaitForURLAsync("**/account/settings");
        await Assertions.Expect(panel).ToHaveCountAsync(0);
    }

    // iPhone zooms the page into a field whose text is under 16px, and leaves it zoomed.
    [Theory]
    [InlineData("invoices")]
    [InlineData("stock-count")]
    [InlineData("reports/top-items?range=custom")]
    [InlineData("products")]
    [InlineData("purchase-orders/new")]
    public async Task Fields_AreLargeEnoughThatAnIPhoneDoesNotZoomIn(string path)
    {
        await LoginAsAdminAsync();
        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync(path);
        await Assertions.Expect(Page.Locator("article input:visible").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        var small = await Page.EvaluateAsync<string[]>("""
            () => [...document.querySelectorAll('input, textarea, select, .mud-select-input')]
                .filter(e => e.getClientRects().length && !['checkbox', 'radio', 'file', 'hidden'].includes(e.type) && parseFloat(getComputedStyle(e).fontSize) < 16)
                .map(e => e.outerHTML.slice(0, 150))
            """);
        Assert.Empty(small);
    }
}
