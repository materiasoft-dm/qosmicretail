using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

/// <summary>
/// Pages that aren't in the sidebar have a Back button: it returns to the page the user came from, or to
/// the page's parent when it was opened directly (a link, a refresh).
/// </summary>
public class BackButtonTests : BlazorTestBase
{
    public BackButtonTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Back => Page.GetByTestId("back-button");

    [Fact]
    public async Task OpenedDirectly_BackGoesToTheParentPage()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("refund-reasons");
        await Back.ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/settings$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ReachedFromAnotherPage_BackReturnsThere()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("products");
        // Products -> Suppliers through the app (a settings page, not the products list's child).
        await Page.EvaluateAsync("() => Blazor.navigateTo('suppliers')");
        await Page.WaitForURLAsync(new Regex(@"/suppliers$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Back.ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }
}
