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

    /// <summary>What went wrong for someone, on the server or on their own device, can be found by who it was.</summary>
    [Fact]
    public async Task Logs_ShowWhatWentWrongForSomeone_DownloadIt_AndClearingAsksFirst()
    {
        await LoginAsAdminAsync();
        var owner = await SignInToNewBusinessAsync();
        await GotoAppAsync("suppliers");
        Assert.Equal(400, (await Page.APIRequest.PostAsync("/api/suppliers", new() { DataObject = new { name = " " } })).Status);
        await Page.RunAndWaitForResponseAsync(() => Page.EvaluateAsync("() => setTimeout(() => { throw new Error('This page broke'); })"),
            r => r.Url.EndsWith("/api/device-log") && r.Ok);

        await Context.ClearCookiesAsync();
        await LoginAsAdminAsync();
        await GotoAppAsync("logs");
        var entries = Page.Locator(".log-entry");
        await FillFieldAsync("Search", owner);
        await ExpectCountAsync(entries, 2); // newest first
        await ExpectTextAsync(entries.First, "This page broke");
        await entries.First.Locator("summary").ClickAsync();
        await ExpectTextAsync(entries.First.Locator("pre"), "on the device: version");
        await ExpectTextAsync(entries.First, "E2E Shop");
        await ExpectTextAsync(entries.Last, "POST /api/suppliers answered 400");
        await ExpectTextAsync(entries.Last, "Name is required.");

        var download = await Page.RunAndWaitForDownloadAsync(() => Page.GetByRole(AriaRole.Link, new() { Name = "Download", Exact = true }).ClickAsync());
        Assert.StartsWith("mercurius-log-", download.SuggestedFilename);
        var text = await File.ReadAllTextAsync(await download.PathAsync());
        Assert.Contains("This page broke", text);
        Assert.Contains(owner, text);

        await Button("Clear all logs").ClickAsync();
        await ExpectTextAsync(Dialog, "can't be undone");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await Button("Refresh").ClickAsync();
        await ExpectCountAsync(entries, 2);
        await Button("Clear all logs").ClickAsync();
        await ButtonIn(Dialog, "Delete logs").ClickAsync();
        await ExpectTextAsync(Page.Locator(".log-empty"), "No errors or warnings here.");

        // Who cleared or took the log stays on record.
        await GotoInAppAsync("audit-trail");
        await ExpectTextAsync(Page.Locator("article.content"), "Deleted the server's log");
        await ExpectTextAsync(Page.Locator("article.content"), "Downloaded the server's log");
        await AssertNoBlazorErrorAsync();
    }
}
