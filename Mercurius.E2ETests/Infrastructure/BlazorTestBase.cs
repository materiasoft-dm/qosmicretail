using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Infrastructure;

/// <summary>
/// Helpers for tests that drive the Blazor WebAssembly app (MudBlazor components) served from the
/// site root. Pages are prerendered by the host and then run on WebAssembly, so tests wait for
/// <c>data-interactive</c> before touching anything — see <see cref="GotoAppAsync"/>.
/// </summary>
public abstract class BlazorTestBase : MercuriusTestBase
{
    // The first load of a fresh browser context downloads and boots the WASM runtime, which is
    // much slower than a server-rendered page; navigations inside the app afterwards are instant.
    protected const int BootTimeoutMs = 60000;
    protected const int UiTimeoutMs = 15000;

    protected BlazorTestBase(MercuriusCollectionFixture fixture) : base(fixture) { }

    /// <summary>
    /// Loads a page and waits until the Blazor app is actually interactive.
    /// </summary>
    /// <remarks>
    /// The app is served from the site root (not /app — LegacyRedirects 301s the old /app paths
    /// here). MainLayout flips <c>.page</c>'s <c>data-interactive</c> to "true" once WebAssembly has
    /// taken over from the prerendered HTML; before that the page is on screen but its buttons do
    /// nothing, so waiting on <c>article.content</c> alone is a race.
    /// </remarks>
    protected async Task GotoAppAsync(string path)
    {
        await Page.GotoAsync("/" + path.TrimStart('/'));
        await WaitForInteractiveAsync();
    }

    /// <summary>Waits for the current Blazor page to finish booting on WebAssembly.</summary>
    protected Task WaitForInteractiveAsync() =>
        Page.Locator(".page[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions { Timeout = BootTimeoutMs });

    /// <summary>A MudBlazor text/numeric field, found by its floating label.</summary>
    protected ILocator Field(string label) => Page.GetByLabel(label).First;

    /// <summary>The first MudBlazor data-table row, once the table has loaded rows.</summary>
    protected ILocator FirstRow => Page.Locator(".mud-table-body tr.mud-table-row").First;

    /// <summary>Types into a search box that filters a MudBlazor table server-side.</summary>
    protected async Task SearchAsync(string label, string term)
    {
        await Field(label).FillAsync(term);
        // The pages debounce the search before re-querying the server.
        await Page.WaitForTimeoutAsync(400);
    }

    /// <summary>
    /// Fills a MudBlazor field and tabs out of it. Fields that aren't Immediate only commit their
    /// value on change/blur, so a bare Fill would leave the component's bound value stale.
    /// </summary>
    protected Task FillFieldAsync(string label, string value) => FillFieldAsync(Field(label), value);

    protected async Task FillFieldAsync(ILocator input, string value)
    {
        await input.WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });
        await input.FillAsync(value);
        await input.PressAsync("Tab");
    }

    /// <summary>Opens a MudSelect by its label and picks an option by its text.</summary>
    protected async Task SelectOptionAsync(string label, string option, ILocator? within = null)
    {
        // Not the .mud-select around it, which is as wide as the page even when the field isn't.
        await (within ?? Page.Locator("body")).Locator(".mud-select .mud-input-control").Filter(new LocatorFilterOptions { Has = Page.Locator($"label:has-text('{label}')") })
            .First.ClickAsync();
        await Page.Locator(".mud-popover-open .mud-list-item").Filter(new LocatorFilterOptions { HasTextString = option })
            .First.ClickAsync();
    }

    /// <summary>Types into a MudAutocomplete and picks the first suggestion containing <paramref name="match"/>.</summary>
    protected async Task PickAutocompleteAsync(ILocator input, string search, string match)
    {
        await input.ClickAsync();
        await input.PressSequentiallyAsync(search, new LocatorPressSequentiallyOptions { Delay = 30 });
        await Page.Locator(".mud-popover-open .mud-list-item").Filter(new LocatorFilterOptions { HasTextString = match })
            .First.ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs });
    }

    /// <summary>Creates a product through the Blazor Add form; leaves the browser on its details page.</summary>
    protected async Task CreateProductViaFormAsync(string name, string sku, string cost = "5", string markup = "100")
    {
        await GotoAppAsync("products/new");
        await FillFieldAsync("Item name", name);
        await FillFieldAsync("SKU", sku);
        await FillFieldAsync("Cost price", cost);
        await FillFieldAsync("Markup %", markup);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create product" }).ClickAsync();
        await Page.WaitForURLAsync(new System.Text.RegularExpressions.Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync(name);
    }

    /// <summary>
    /// Creates a product through the Blazor Add form; leaves the browser on its details page.
    /// Returns the product's display name.
    /// </summary>
    protected async Task<string> CreateTestProductAsync(string namePrefix = "E2E Product")
    {
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var name = $"{namePrefix} {stamp}";
        await CreateProductViaFormAsync(name, $"E2E-{stamp}");
        return name;
    }

    /// <summary>
    /// Creates a supplier through the Suppliers page's Add dialog. Returns the supplier's name.
    /// </summary>
    protected async Task<string> CreateTestSupplierAsync(string namePrefix = "E2E Supplier")
    {
        var name = $"{namePrefix} {Guid.NewGuid().ToString("N")[..8]}";
        await GotoAppAsync("suppliers");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add Supplier" }).ClickAsync();
        await FillFieldAsync("Supplier name", name);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.Locator(".mud-table-body")).ToContainTextAsync(name,
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        return name;
    }

    /// <summary>Moves inside the running app, like a click on a link: much quicker than loading the page again.</summary>
    protected async Task GotoInAppAsync(string path)
    {
        await Page.EvaluateAsync("p => Blazor.navigateTo(p)", "/" + path);
        // Not WaitForURLAsync, which can miss a change that comes at once.
        await Assertions.Expect(Page).ToHaveURLAsync($"{BaseUrl}/{path}", new PageAssertionsToHaveURLOptions { Timeout = UiTimeoutMs });
    }

    /// <summary>Repeats an async check in the page until it's true. (WaitForFunctionAsync takes a Promise as true at once.)</summary>
    protected async Task WaitUntilAsync(string asyncCheck, int timeoutMs = 30000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!await Page.EvaluateAsync<bool>(asyncCheck))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Timed out after {timeoutMs} ms waiting for: {asyncCheck}");
            await Task.Delay(500);
        }
    }

    protected static string Stamp() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>A table row containing the text.</summary>
    protected ILocator Row(string text) =>
        Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = text });

    protected ILocator Dialog => Page.Locator(".mud-dialog");

    protected static ILocator ButtonIn(ILocator scope, string name) =>
        scope.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = name, Exact = true });

    protected ILocator Button(string name) => ButtonIn(Page.Locator("article.content"), name);

    protected static Task ExpectTextAsync(ILocator locator, string text) =>
        Assertions.Expect(locator).ToContainTextAsync(text, new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

    protected static Task ExpectCountAsync(ILocator locator, int count) =>
        Assertions.Expect(locator).ToHaveCountAsync(count, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

    protected static Task ExpectVisibleAsync(ILocator locator) =>
        Assertions.Expect(locator).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

    // The app's own API as whoever is signed in, to set up what a test isn't about.
    protected async Task<JsonElement> ApiGetAsync(string url) => await JsonOfAsync(await Page.APIRequest.GetAsync(url));

    protected async Task<JsonElement> ApiPostAsync(string url, object body) =>
        await JsonOfAsync(await Page.APIRequest.PostAsync(url, new APIRequestContextOptions { DataObject = body }));

    protected async Task<JsonElement> ApiPutAsync(string url, object body) =>
        await JsonOfAsync(await Page.APIRequest.PutAsync(url, new APIRequestContextOptions { DataObject = body }));

    private static async Task<JsonElement> JsonOfAsync(IAPIResponse response)
    {
        var text = await response.TextAsync();
        Assert.True(response.Ok, $"{response.Url} answered {response.Status}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>A product with stock, made through the API. Returns its id.</summary>
    protected async Task<int> ApiCreateProductAsync(string name, decimal price = 10, decimal stock = 0, decimal cost = 5, decimal? wholesalePrice = null)
    {
        var product = await ApiPostAsync("/api/products", new
        {
            name, productCode = $"SKU-{Stamp()}", currentCostPrice = cost, markUpPercentage = 0, currentSalePrice = price, wholesalePrice, lowStockCount = 0
        });
        var id = product.GetProperty("id").GetInt32();
        if (stock > 0)
        {
            await ApiPostAsync("/api/medicine-batches", new
            {
                productId = id, batchNumber = "E2E", expiryDate = "9999-12-31", unitCost = cost, unitSalePrice = price, initialQuantity = stock
            });
        }
        return id;
    }

    protected async Task<int> ApiCreateSupplierAsync(string name) =>
        (await ApiPostAsync("/api/suppliers", new { name })).GetProperty("id").GetInt32();

    protected const string StaffPassword = "Staff#Pass12";

    /// <summary>A new user in the current business with a role of its own holding just these permissions. Returns the email.</summary>
    protected async Task<string> ApiCreateStaffAsync(string firstName, params string[] pages)
    {
        var stamp = Stamp();
        var role = await ApiPostAsync("/api/roles", new { name = $"E2E {firstName} {stamp}", pages });
        var email = $"{firstName.ToLowerInvariant()}-{stamp}@example.com";
        await ApiPostAsync("/api/users", new
        {
            email, firstName, lastName = stamp, password = StaffPassword, roleIds = new[] { role.GetProperty("id").GetString() }, requirePasswordChange = false
        });
        return email;
    }

    /// <summary>
    /// Makes a business of its own through Platform Admin and signs in as its administrator, for a test that
    /// counts rows or changes settings the other tests share. Needs the platform admin signed in.
    /// </summary>
    protected async Task<string> SignInToNewBusinessAsync(string businessType = "pharmacy")
    {
        var stamp = Stamp();
        var email = $"owner-{stamp}@example.com";
        await ApiPostAsync("/api/platform/tenants", new
        {
            tenantName = $"E2E Shop {stamp}", businessType, firstLocationName = "Main", adminEmail = email, adminPassword = StaffPassword, requirePasswordChange = false
        });
        await Context.ClearCookiesAsync();
        await LoginAsync(email, StaffPassword);
        return email;
    }

    /// <summary>Blazor shows #blazor-error-ui whenever a component throws an unhandled exception.</summary>
    // Also the layout's page-error message: MainLayout's ErrorBoundary now catches what used to
    // surface as #blazor-error-ui, so a page that throws must still fail the test.
    protected async Task AssertNoBlazorErrorAsync()
    {
        await Assertions.Expect(Page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        await Assertions.Expect(Page.Locator("#pageError")).ToHaveCountAsync(0);
    }
}
