using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

public class SettingsTests : BlazorTestBase
{
    public SettingsTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    [Fact]
    public async Task DatabaseBackups_Loads()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("database-backups");

        // Either the backup table (SQLite) or the "hosted on SQL Server" notice is a correct render;
        // the point is that the page resolves its data and shows no unhandled error.
        await Page.Locator("article.content .mud-table, article.content .mud-alert").First
            .WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });

        var content = await Page.ContentAsync();
        Assert.DoesNotContain("error occurred while processing your request", content, StringComparison.OrdinalIgnoreCase);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task SettingsIndex_Loads()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("settings");

        // Settings is a grid of links to the other config pages (MudButton with an Href renders as <a>).
        await Assertions.Expect(Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Manage" }).First)
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

        var content = await Page.ContentAsync();
        Assert.DoesNotContain("error occurred while processing your request", content, StringComparison.OrdinalIgnoreCase);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task SettingsSearch_NarrowsTheCards()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("settings");

        var cards = Page.Locator("article.content .settings-card");
        var search = Page.GetByPlaceholder("Search settings");
        await Assertions.Expect(cards.First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        var all = await cards.CountAsync();

        // Any case, words in any order, title or description.
        await search.FillAsync("REASONS refund");
        await Assertions.Expect(cards).ToHaveCountAsync(1);
        await Assertions.Expect(cards).ToContainTextAsync("Refund Reasons");
        await Assertions.Expect(Page.Locator(".settings-section-title")).ToHaveCountAsync(1);

        // A word people use that isn't on the card.
        await search.FillAsync("permissions");
        await Assertions.Expect(cards).ToHaveCountAsync(1);
        await Assertions.Expect(cards).ToContainTextAsync("Roles");

        await search.FillAsync("zzzz");
        await Assertions.Expect(cards).ToHaveCountAsync(0);
        await Assertions.Expect(Page.GetByText("No settings match \"zzzz\".")).ToBeVisibleAsync();

        await search.FillAsync("");
        await Assertions.Expect(cards).ToHaveCountAsync(all);

        await search.FillAsync("supplier who you buy");
        await cards.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Manage" }).ClickAsync();
        await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/suppliers", new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }
}
