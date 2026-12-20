using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Lists have no pager: the next rows load as the list is scrolled (InfiniteScroll).</summary>
public class InfiniteScrollTests : BlazorTestBase
{
    public InfiniteScrollTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    [Fact]
    public async Task CustomersList_LoadsMoreRowsWhenScrolled_AndANewSearchStartsOver()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("customers");

        var stamp = DateTime.UtcNow.Ticks.ToString()[^6..];
        var lastName = $"Scroll{stamp}";
        await Page.EvaluateAsync(@"async ([lastName]) => {
            for (let i = 0; i < 60; i++) {
                const r = await fetch('/api/customers', { method: 'POST', headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ firstName: 'Person' + String(i).padStart(2, '0'), lastName }) });
                if (!r.ok) throw new Error('create customer ' + r.status + ' ' + await r.text());
            }
        }", new object[] { lastName });

        var rows = Page.Locator(".mud-table-body tr.mud-table-row");
        var count = Page.GetByTestId("infinite-count");
        await SearchAsync("Search by name, phone, email or ID...", lastName);

        // A short window so the marker starts off screen; the first page is 50 rows.
        await Page.SetViewportSizeAsync(1280, 700);
        await Assertions.Expect(count).ToHaveTextAsync("Showing 50 of 60", new() { Timeout = UiTimeoutMs });
        await Assertions.Expect(rows).ToHaveCountAsync(50);
        await Assertions.Expect(Page.GetByTestId("infinite-more")).ToBeVisibleAsync();

        // Scrolling to the end loads the rest, appended under the first 50.
        await Page.GetByTestId("infinite-scroll").ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(60, new() { Timeout = UiTimeoutMs });
        await Assertions.Expect(count).ToHaveTextAsync("Showing 60 of 60");
        await Assertions.Expect(Page.GetByTestId("infinite-more")).ToHaveCountAsync(0);

        // A new search starts again from the top.
        await SearchAsync("Search by name, phone, email or ID...", $"Person05");
        await Assertions.Expect(rows).ToHaveCountAsync(1, new() { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ProductsList_HasNoPager()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("products");
        await Assertions.Expect(Page.GetByTestId("infinite-scroll")).ToBeAttachedAsync(new() { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".mud-table-pagination")).ToHaveCountAsync(0);
        await AssertNoBlazorErrorAsync();
    }
}
