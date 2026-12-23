using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Changes made without a connection that the server then refuses, and settings that need a connection.</summary>
public class OutboxTests : BlazorTestBase
{
    public OutboxTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Indicator => Page.Locator("#syncIndicator");

    private async Task AddSupplierOfflineAsync(string name)
    {
        await Button("Add Supplier").ClickAsync();
        await FillFieldAsync("Supplier name", name);
        await ButtonIn(Dialog, "Save").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
    }

    [Fact]
    public async Task ARefusedChange_IsShownWithTheReason_ThenRetriedOrDiscarded()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var taken = await ApiCreateSupplierAsync("Taken Name");
        await GotoAppAsync("suppliers");
        await ExpectVisibleAsync(Row("Taken Name"));

        await Context.SetOfflineAsync(true);
        await AddSupplierOfflineAsync("Taken Name");
        await ExpectTextAsync(Indicator, "1 waiting");
        await AddSupplierOfflineAsync("TAKEN NAME");
        await ExpectTextAsync(Indicator, "2 waiting");
        await Context.SetOfflineAsync(false);

        // Both are refused, with the server's reason, and stay until someone decides.
        await GotoInAppAsync("outbox");
        await Assertions.Expect(Page.GetByText("Refused", new() { Exact = true })).ToHaveCountAsync(2, new() { Timeout = 60000 });
        await ExpectVisibleAsync(Page.GetByText("There's already a supplier named \"Taken Name\".").First);

        // The name is free again: retrying sends the first; the second is dropped.
        var renamed = await Page.APIRequest.PutAsync($"/api/suppliers/{taken}", new() { DataObject = new { name = "Renamed", isActive = true } });
        Assert.True(renamed.Ok, await renamed.TextAsync());
        await Button("Retry").First.ClickAsync();
        await ExpectCountAsync(Button("Discard"), 1);
        await Button("Discard").ClickAsync();
        await ExpectTextAsync(Dialog, "never reach the server");
        await ButtonIn(Dialog, "Discard").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Nothing waiting"));

        var suppliers = (await ApiGetAsync("/api/suppliers")).GetProperty("items").EnumerateArray().Select(s => s.GetProperty("name").GetString()).Order();
        Assert.Equal(new[] { "Renamed", "Taken Name" }, suppliers);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>A setting that can't wait in the outbox says it needs a connection; what was typed stays, and it saves once back online.</summary>
    [Fact]
    public async Task AnOnlineOnlySetting_SavedOffline_SaysItNeedsAConnection()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await GotoAppAsync("product-categories");
        await ExpectVisibleAsync(Row("Vitamins"));

        await Context.SetOfflineAsync(true);
        await Button("Add Category").ClickAsync();
        await FillFieldAsync("Name", "Herbal");
        await Button("Save").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("This needs a connection. Try again when you're back online."));
        await Assertions.Expect(Field("Name")).ToHaveValueAsync("Herbal");
        await AssertNoBlazorErrorAsync();

        await Context.SetOfflineAsync(false);
        await Button("Save").ClickAsync();
        await ExpectCountAsync(Row("Herbal"), 1);
        await AssertNoBlazorErrorAsync();
    }
}
