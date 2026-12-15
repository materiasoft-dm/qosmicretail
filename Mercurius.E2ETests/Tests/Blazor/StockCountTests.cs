using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// Monthly stock count (Inventory → Monthly Stock Count): staff enter counts into a draft they can come
/// back to, submit it, and only a user with the approve permission applies the differences to stock (as
/// "Monthly stock count" adjustments) or sends it back. Staff never see the system's number. Each test
/// uses its own month, since there's one count per month and the tests share a database.
/// </summary>
public class StockCountTests : BlazorTestBase
{
    public StockCountTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private const string CountPage = "Monthly Stock Count";
    private const string ApprovePage = "Monthly Stock Count - Approve";
    private const string StaffPassword = "Count-Staff-1!";

    private static string? ShotDir => Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");

    private async Task<int> CreateProductAsync(string prefix)
    {
        await CreateTestProductAsync(prefix);
        return int.Parse(Page.Url.TrimEnd('/').Split('/').Last());
    }

    private async Task<(string Name, decimal Stock)> ProductAsync(IAPIRequestContext api, int id)
    {
        var json = (await (await api.GetAsync($"/api/products/{id}")).JsonAsync())!.Value;
        return (json.GetProperty("name").GetString()!, json.GetProperty("currentStock").GetDecimal());
    }

    private static async Task<IAPIResponse> SaveLineAsync(IAPIRequestContext api, string period, int productId, decimal counted) =>
        await api.PostAsync($"/api/stock-count/{period}/lines",
            new APIRequestContextOptions { DataObject = new { productId, period, countedQuantity = counted } });

    private static async Task<JsonElement> SheetAsync(IAPIRequestContext api, string period, string filter = "all") =>
        (await (await api.GetAsync($"/api/stock-count?period={period}&filter={filter}&pageSize=200")).JsonAsync())!.Value;

    // Gives a product a starting stock the way the feature itself would: an approved count in a past month.
    private async Task SetStockAsync(int productId, decimal stock, string period)
    {
        var api = Context.APIRequest;
        Assert.True((await SaveLineAsync(api, period, productId, stock)).Ok);
        Assert.True((await api.PostAsync($"/api/stock-count/{period}/submit")).Ok);
        var approve = await api.PostAsync($"/api/stock-count/{period}/approve", new APIRequestContextOptions { DataObject = new { note = "" } });
        Assert.True(approve.Ok, await approve.TextAsync());
    }

    // A role that can count but not approve, and a user with it, signed in in a browser of their own.
    private async Task<IPage> SignInStaffAsync(string stamp)
    {
        var role = await Context.APIRequest.PostAsync("/api/roles", new APIRequestContextOptions
        {
            DataObject = new { name = $"E2E Counter {stamp}", pages = new[] { CountPage, "Dashboard Page" } }
        });
        Assert.True(role.Ok, await role.TextAsync());
        var roleId = (await role.JsonAsync())!.Value.GetProperty("id").GetString();
        var email = $"counter-{stamp}@e2e.test";
        var user = await Context.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email, firstName = "Cora", lastName = "Counter", password = StaffPassword, roleIds = new[] { roleId }, requirePasswordChange = false }
        });
        Assert.True(user.Ok, await user.TextAsync());

        var context = await Fixture.Browser.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = BaseUrl,
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 390, Height = 844 },
            DeviceScaleFactor = 2,
            IsMobile = true,
            HasTouch = true
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync(LoginPath);
        await page.FillAsync("#email", email);
        await page.FillAsync("#password", StaffPassword);
        await page.ClickAsync("#loginSubmit");
        await page.WaitForURLAsync(url => !url.Contains(LoginPath), new PageWaitForURLOptions { Timeout = 30000 });
        return page;
    }

    private static async Task GotoAsync(IPage page, string path)
    {
        await page.GotoAsync(path);
        await page.Locator(".page[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions { Timeout = BootTimeoutMs });
    }

    private static ILocator RowFor(IPage page, string name) =>
        page.GetByTestId("count-row").Filter(new LocatorFilterOptions { HasTextString = name });

    private static async Task CountAsync(IPage page, string name, string quantity)
    {
        await page.GetByTestId("count-search").Locator("xpath=self::input | .//input").FillAsync(name);
        var row = RowFor(page, name);
        await Assertions.Expect(row).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await row.GetByTestId("count-input").Locator("xpath=self::input | .//input").FillAsync(quantity);
        await row.GetByTestId("count-save").ClickAsync();
    }

    [Fact]
    public async Task StaffCountIntoADraft_SubmitIt_AndOnlyTheApproverAppliesTheDifferences()
    {
        await LoginAsAdminAsync();
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var period = DateTime.Now.ToString("yyyy-MM");
        var a = await CreateProductAsync("E2E Count A");
        var b = await CreateProductAsync("E2E Count B");
        await SetStockAsync(a, 10, "2019-01");
        var (nameA, stockA) = await ProductAsync(Context.APIRequest, a);
        var (nameB, stockB) = await ProductAsync(Context.APIRequest, b);
        Assert.Equal(10m, stockA);
        Assert.Equal(0m, stockB);

        // Staff (count only) open the page on a phone and count two items.
        var staff = await SignInStaffAsync(stamp);
        await GotoAsync(staff, $"stock-count?month={period}");
        await Assertions.Expect(staff.GetByTestId("count-status")).ToHaveAttributeAsync("data-status", "NotStarted",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
        await CountAsync(staff, nameA, "8");
        await Assertions.Expect(RowFor(staff, nameA).GetByTestId("count-value")).ToHaveTextAsync("8", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        // Counted blind: no system number, no difference.
        await Assertions.Expect(RowFor(staff, nameA).GetByTestId("count-diff")).ToHaveCountAsync(0);
        await Assertions.Expect(RowFor(staff, nameA)).Not.ToContainTextAsync("system had");
        if (!string.IsNullOrEmpty(ShotDir))
        {
            await staff.GetByTestId("count-search").Locator("xpath=self::input | .//input").FillAsync("E2E Count");
            await Assertions.Expect(RowFor(staff, nameB)).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
            await staff.WaitForTimeoutAsync(500);
            await staff.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "phone-staff-counting.png") });
        }
        await CountAsync(staff, nameB, "3");
        await Assertions.Expect(RowFor(staff, nameB).GetByTestId("count-value")).ToHaveTextAsync("3", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });

        // They come back later: the draft kept both, and a count can be changed.
        await GotoAsync(staff, $"stock-count?month={period}");
        await Assertions.Expect(staff.GetByTestId("count-status")).ToHaveAttributeAsync("data-status", "Draft",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
        await staff.GetByTestId("count-filter-counted").ClickAsync();
        await staff.GetByTestId("count-search").Locator("xpath=self::input | .//input").FillAsync("E2E Count");
        await Assertions.Expect(RowFor(staff, nameA)).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(RowFor(staff, nameB)).ToBeVisibleAsync();
        await RowFor(staff, nameB).GetByTestId("count-edit").ClickAsync();
        var editInput = RowFor(staff, nameB).GetByTestId("count-input").Locator("xpath=self::input | .//input");
        await Assertions.Expect(editInput).ToHaveValueAsync("3", new LocatorAssertionsToHaveValueOptions { Timeout = UiTimeoutMs });
        await editInput.FillAsync("4");
        await editInput.PressAsync("Tab");
        await RowFor(staff, nameB).GetByTestId("count-save").ClickAsync();
        await Assertions.Expect(RowFor(staff, nameB).GetByTestId("count-value")).ToHaveTextAsync("4", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        if (!string.IsNullOrEmpty(ShotDir))
            await staff.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "phone-staff-draft.png") });

        // No approving for staff, and nothing has touched stock yet.
        await Assertions.Expect(staff.GetByTestId("count-approve")).ToHaveCountAsync(0);
        Assert.Equal(403, (await staff.Context.APIRequest.PostAsync($"/api/stock-count/{period}/approve",
            new APIRequestContextOptions { DataObject = new { note = "" } })).Status);
        Assert.Equal(10m, (await ProductAsync(Context.APIRequest, a)).Stock);

        // Submit: confirmed, then locked.
        await staff.GetByTestId("count-submit").ClickAsync();
        await staff.Locator(".mud-dialog").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Submit" }).ClickAsync();
        await Assertions.Expect(staff.GetByTestId("count-status")).ToHaveAttributeAsync("data-status", "Submitted",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(staff.GetByTestId("count-input")).ToHaveCountAsync(0);
        Assert.Equal(409, (await SaveLineAsync(staff.Context.APIRequest, period, a, 1)).Status);
        if (!string.IsNullOrEmpty(ShotDir))
            await staff.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "phone-staff-submitted.png") });
        await staff.Context.CloseAsync();

        // The approver lands on the submitted count, sees what didn't match, and approves it.
        await Page.SetViewportSizeAsync(1280, 900);
        await GotoAppAsync("stock-count");
        await Assertions.Expect(Page.GetByTestId("count-status")).ToHaveAttributeAsync("data-status", "Submitted",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
        await Page.GetByTestId("count-search").Locator("xpath=self::input | .//input").FillAsync("E2E Count");
        await Assertions.Expect(RowFor(Page, nameA).GetByTestId("count-diff")).ToHaveTextAsync("−2", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(RowFor(Page, nameB).GetByTestId("count-diff")).ToHaveTextAsync("+4");
        await Assertions.Expect(RowFor(Page, nameA)).ToContainTextAsync("Cora Counter");
        if (!string.IsNullOrEmpty(ShotDir))
        {
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "desktop-approver-review.png") });
            await Page.SetViewportSizeAsync(390, 844);
            await Page.WaitForTimeoutAsync(500);
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "phone-approver-review.png"), FullPage = true });
            await Page.SetViewportSizeAsync(1280, 900);
        }

        await Page.GetByTestId("count-approve").ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await Assertions.Expect(dialog).ToContainTextAsync("didn't match");
        await dialog.GetByTestId("count-review-confirm").ClickAsync();
        await Assertions.Expect(Page.GetByTestId("count-status")).ToHaveAttributeAsync("data-status", "Approved",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
        if (!string.IsNullOrEmpty(ShotDir))
        {
            await Page.WaitForTimeoutAsync(500);
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "desktop-approved.png") });
        }
        await AssertNoBlazorErrorAsync();

        // Stock now equals the count, through adjustments with the count's reasons.
        Assert.Equal(8m, (await ProductAsync(Context.APIRequest, a)).Stock);
        Assert.Equal(4m, (await ProductAsync(Context.APIRequest, b)).Stock);
        var adjustments = (await (await Context.APIRequest.GetAsync($"/api/adjustments?search={Uri.EscapeDataString("E2E Count")}&pageSize=50")).JsonAsync())!.Value
            .GetProperty("items").EnumerateArray().ToList();
        var forA = adjustments.Where(x => x.GetProperty("productId").GetInt32() == a).ToList();
        Assert.Contains(forA, x => x.GetProperty("reasonName").GetString() == "Monthly stock count (decrease)" && x.GetProperty("quantity").GetDecimal() == 2m);
        Assert.Contains(adjustments, x => x.GetProperty("productId").GetInt32() == b
            && x.GetProperty("reasonName").GetString() == "Monthly stock count" && x.GetProperty("quantity").GetDecimal() == 4m);

        // Approving twice is refused and changes nothing.
        Assert.Equal(409, (await Context.APIRequest.PostAsync($"/api/stock-count/{period}/approve",
            new APIRequestContextOptions { DataObject = new { note = "" } })).Status);
        Assert.Equal(8m, (await ProductAsync(Context.APIRequest, a)).Stock);
    }

    [Fact]
    public async Task SendBack_ReturnsTheCountToDraft_WithTheNote_AndStockIsUntouched()
    {
        await LoginAsAdminAsync();
        const string period = "2019-02";
        var a = await CreateProductAsync("E2E Count Back");
        var api = Context.APIRequest;

        Assert.True((await SaveLineAsync(api, period, a, 5)).Ok);
        Assert.True((await api.PostAsync($"/api/stock-count/{period}/submit")).Ok);

        await GotoAppAsync($"stock-count?month={period}");
        await Assertions.Expect(Page.GetByTestId("count-status")).ToHaveAttributeAsync("data-status", "Submitted",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
        await Page.GetByTestId("count-return").ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await dialog.Locator("textarea").First.FillAsync("Recount the top shelf");
        await dialog.GetByTestId("count-review-confirm").ClickAsync();
        await Assertions.Expect(Page.GetByTestId("count-status")).ToHaveAttributeAsync("data-status", "Draft",
            new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByTestId("count-sent-back")).ToContainTextAsync("Recount the top shelf");

        var sheet = await SheetAsync(api, period);
        Assert.Equal("Draft", sheet.GetProperty("status").GetString());
        Assert.Equal(0m, (await ProductAsync(api, a)).Stock);
        // Editable again.
        Assert.True((await SaveLineAsync(api, period, a, 6)).Ok);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ACountEnteredOffline_WaitsOnTheDevice_AndIsSavedWhenBackOnline()
    {
        await LoginAsAdminAsync();
        const string period = "2019-03";
        var id = await CreateProductAsync("E2E Count Offline");
        var (name, _) = await ProductAsync(Context.APIRequest, id);

        await GotoAppAsync($"stock-count?month={period}");
        await Page.WaitForFunctionAsync("() => navigator.serviceWorker && navigator.serviceWorker.controller !== null",
            null, new PageWaitForFunctionOptions { Timeout = 60000 });
        await WaitUntilAsync($"async () => (await window.mercuriusOfflineStore.getAllProducts()).some(p => p.name === {JsonSerializer.Serialize(name)})");

        await Context.SetOfflineAsync(true);
        await Page.GetByTestId("count-search").Locator("xpath=self::input | .//input").FillAsync(name);
        await Assertions.Expect(Page.Locator("#countOfflineNotice")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        var row = RowFor(Page, name);
        await Assertions.Expect(row).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await row.GetByTestId("count-input").Locator("xpath=self::input | .//input").FillAsync("7");
        await row.GetByTestId("count-save").ClickAsync();
        await Assertions.Expect(row.GetByTestId("count-queued")).ToContainTextAsync("Counted 7", new LocatorAssertionsToContainTextOptions { Timeout = 30000 });

        await Context.SetOfflineAsync(false);
        await Assertions.Expect(Page.Locator("#syncIndicator")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 60000 });
        var sheet = await SheetAsync(Context.APIRequest, period, "counted");
        var item = sheet.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetInt32() == id);
        Assert.Equal(7m, item.GetProperty("count").GetProperty("countedQuantity").GetDecimal());
        Assert.Equal("Draft", sheet.GetProperty("status").GetString());
    }

    // Polls a JS condition (WaitForFunctionAsync treats an async function's Promise as truthy).
    private async Task WaitUntilAsync(string asyncPredicate, int timeoutMs = 60000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await Page.EvaluateAsync<bool>(asyncPredicate)) return;
            await Page.WaitForTimeoutAsync(250);
        }
        throw new TimeoutException("Condition not met: " + asyncPredicate);
    }
}
