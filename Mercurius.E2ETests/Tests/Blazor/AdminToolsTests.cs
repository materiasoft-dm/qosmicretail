using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Settings and Reports cards, and the platform admin's server logs.</summary>
public class AdminToolsTests : BlazorTestBase
{
    public AdminToolsTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    /// <summary>Every card leads somewhere, and Settings stays highlighted in the menu on the pages it leads to.</summary>
    [Fact]
    public async Task EveryCard_OpensItsPage_AndSettingsStaysHighlighted()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("settings");
        await ExpectVisibleAsync(Page.Locator(".settings-card").First);
        var settings = await HrefsAsync(".settings-card a");
        Assert.True(settings.Length > 18, $"Only {settings.Length} cards");
        foreach (var href in settings)
        {
            await GotoInAppAsync(href);
            await ExpectVisibleAsync(Page.Locator("article.content .mud-typography-h4, article.content h1").First);
            await ExpectVisibleAsync(Page.Locator(".sidebar-nav a.active[href='settings']"));
            await ExpectCountAsync(Page.GetByText("have access to this page"), 0);
            await AssertNoBlazorErrorAsync();
        }

        await GotoInAppAsync("reports");
        await ExpectVisibleAsync(Page.GetByRole(AriaRole.Link, new() { Name = "Open", Exact = true }).First);
        foreach (var href in await HrefsAsync("article.content .mud-card a"))
        {
            await GotoInAppAsync(href);
            await ExpectVisibleAsync(Page.Locator("article.content .mud-typography-h4, article.content h1").First);
            await AssertNoBlazorErrorAsync();
        }
    }

    private Task<string[]> HrefsAsync(string selector) =>
        Page.EvaluateAsync<string[]>("s => [...document.querySelectorAll(s)].map(a => a.getAttribute('href'))", selector);

    [Fact]
    public async Task Logs_OpenAndDownload_AndClearingAsksFirst()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("logs");
        await ExpectTextAsync(FirstRow, "mercurius_");
        var name = (await FirstRow.Locator("td").First.InnerTextAsync()).Trim();

        var download = await Page.RunAndWaitForDownloadAsync(() => FirstRow.Locator("[aria-label='Download']").ClickAsync());
        Assert.Equal(name, download.SuggestedFilename);

        // Cancel: the files stay.
        await Button("Clear all logs").ClickAsync();
        await ExpectTextAsync(Dialog, "can't be undone");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await FirstRow.ClickAsync();
        await ExpectVisibleAsync(Page.GetByRole(AriaRole.Heading, new() { Name = name }));
        // Errors, if any test caused one, or a line saying there are none.
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("UNHANDLED EXCEPTION|Nothing was logged"),
            new() { Timeout = UiTimeoutMs });
        await Button("Back to file list").ClickAsync();
        await ExpectTextAsync(FirstRow, name);
        await AssertNoBlazorErrorAsync();
    }
}
