using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

/// <summary>Settings → Discounts: add a percentage or fixed-amount discount, edit it, switch it off.</summary>
public class DiscountTests : BlazorTestBase
{
    public DiscountTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Dialog => Page.Locator(".mud-dialog");
    private ILocator Row(string name) => Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = name });

    private async Task SaveAsync() =>
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save" }).ClickAsync();

    private async Task ExpectClosedAsync() =>
        await Assertions.Expect(Dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

    private async Task OpenAddAsync()
    {
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add Discount" }).ClickAsync();
        await Assertions.Expect(Dialog).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
    }

    [Fact]
    public async Task Discounts_AddPercentageAndFixedAmount_ThenEditAndDeactivate()
    {
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var senior = $"Senior {stamp}";
        var promo = $"Promo {stamp}";
        await LoginAsAdminAsync();

        await GotoAppAsync("settings");
        await Page.Locator("article.content a[href='discounts']").First.ClickAsync();
        await Page.WaitForURLAsync("**/discounts");

        // Percentage is the default; over 100% is refused.
        await OpenAddAsync();
        await FillFieldAsync(Dialog.GetByLabel("Name"), senior);
        await FillFieldAsync(Dialog.GetByLabel("Percent off"), "120");
        await SaveAsync();
        await Assertions.Expect(Dialog).ToContainTextAsync("can't be more than 100");
        await FillFieldAsync(Dialog.GetByLabel("Percent off"), "20");
        await SaveAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Row(senior)).ToContainTextAsync("Percentage");
        await Assertions.Expect(Row(senior)).ToContainTextAsync("20%");

        // Fixed amount; the same name twice is refused.
        await OpenAddAsync();
        await FillFieldAsync(Dialog.GetByLabel("Name"), senior.ToUpperInvariant());
        await Dialog.GetByText("Fixed amount").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("Amount off"), "50.50");
        await SaveAsync();
        await Assertions.Expect(Dialog).ToContainTextAsync("already a discount with this name");
        await FillFieldAsync(Dialog.GetByLabel("Name"), promo);
        await SaveAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Row(promo)).ToContainTextAsync("Fixed amount");
        await Assertions.Expect(Row(promo)).ToContainTextAsync("₱50.50");

        // Edit: change the type and switch it off.
        await Row(promo).GetByRole(AriaRole.Button).ClickAsync();
        await Assertions.Expect(Dialog.GetByLabel("Amount off")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^50\.50*$"));
        await Dialog.GetByText("Percentage").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("Percent off"), "5");
        await Dialog.Locator(".mud-switch").ClickAsync();
        await SaveAsync();
        await ExpectClosedAsync();
        await Assertions.Expect(Row(promo)).ToContainTextAsync("5%");
        await Assertions.Expect(Row(promo)).ToContainTextAsync("Inactive");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Discounts_StaleEdit_IsRefused()
    {
        await LoginAsAdminAsync();
        var name = $"Stale {Guid.NewGuid():N}"[..14];
        var created = await Context.APIRequest.PostAsync("/api/discounts",
            new APIRequestContextOptions { DataObject = new { name, isPercentage = true, value = 10 } });
        Assert.True(created.Ok, await created.TextAsync());
        var json = (await created.JsonAsync())!.Value;
        var url = $"/api/discounts/{json.GetProperty("id").GetInt32()}";
        var edit = new APIRequestContextOptions
        {
            DataObject = new { name, isPercentage = true, value = 15, isActive = true, version = json.GetProperty("version").GetInt32() }
        };
        var first = await Context.APIRequest.PutAsync(url, edit);
        Assert.True(first.Ok, await first.TextAsync());
        Assert.Equal(409, (await Context.APIRequest.PutAsync(url, edit)).Status);
    }
}
