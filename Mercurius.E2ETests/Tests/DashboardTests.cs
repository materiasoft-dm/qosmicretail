using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

public class DashboardTests : BlazorTestBase
{
    public DashboardTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    [Fact]
    public async Task Dashboard_LoadsAfterLogin()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        await Assertions.Expect(Page).ToHaveTitleAsync(
            new System.Text.RegularExpressions.Regex("Dashboard", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

        // The KPI strip is driven by the dashboard API, so its presence means the data arrived.
        await Assertions.Expect(Page.Locator(".kpi").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

        var content = await Page.ContentAsync();
        Assert.DoesNotContain("error occurred while processing your request", content, StringComparison.OrdinalIgnoreCase);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Dashboard_EditTargetsIcon_SavesBranchTargets()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");

        var daily = Page.Locator("[data-widget='DailySalesWidget']");
        // The pencil only shows while customizing the dashboard.
        await Assertions.Expect(daily.Locator(".edit-targets")).ToHaveCountAsync(0);
        await Page.Locator("#customizeDashboard").ClickAsync();
        await daily.Locator(".edit-targets").ClickAsync();

        var dialog = Page.Locator(".mud-dialog");
        await Assertions.Expect(dialog.GetByRole(AriaRole.Heading, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Sales targets") })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        // Only the targets: the rest of the branch form stays out of the way.
        await Assertions.Expect(dialog.GetByLabel("Branch name")).ToHaveCountAsync(0);

        await dialog.GetByLabel("Daily sales target").FillAsync("5000");
        await dialog.GetByLabel("Monthly sales target").FillAsync("150000");
        await dialog.GetByLabel("Monthly sales target").PressAsync("Tab");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await Assertions.Expect(daily.Locator(".target-goal")).ToContainTextAsync("₱5,000.00", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("[data-widget='PreviousMonthSalesWidget'] .target-goal")).ToContainTextAsync("₱150,000.00");
        await AssertNoBlazorErrorAsync();
    }
}
