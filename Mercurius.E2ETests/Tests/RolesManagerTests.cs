using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

public class RolesManagerTests : BlazorTestBase
{
    public RolesManagerTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    [Fact]
    public async Task RolesList_Loads()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("roles-manager");
        await FirstRow.WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });
        // The seeded roles must be there, not just an empty grid.
        await Assertions.Expect(Page.Locator(".mud-table-body")).ToContainTextAsync("Administrator",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// Creating a role and ticking permissions is the surviving equivalent of the old MVC Edit page's
    /// "Update Permissions" — the properties under test (a role's page permissions actually persist)
    /// are unchanged. The MVC page's AmbiguousMatchException failure mode has no counterpart here:
    /// a Blazor page is one component with one click handler, not action methods resolved by name.
    /// </summary>
    [Fact]
    public async Task CreateRole_WithSelectedPermission_AppearsInList()
    {
        await LoginAsAdminAsync();
        var name = $"E2E Role {Guid.NewGuid().ToString("N")[..8]}";
        await GotoAppAsync("roles-manager");

        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New Role" }).ClickAsync();
        await FillFieldAsync("Role name", name);
        await Action("Products", "View product list").Locator(".mud-checkbox").ClickAsync();
        await Save();

        await Assertions.Expect(Page.Locator(".mud-table-body")).ToContainTextAsync(name,
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// A page's checkbox ticks or clears everything under it, and shows the mixed state when only
    /// some of its actions are ticked.
    /// </summary>
    [Fact]
    public async Task PageCheckbox_ControlsItsActions_AndShowsMixedState()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("roles-manager");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New Role" }).ClickAsync();

        var products = Group("Products");
        var add = Action("Products", "Add product");
        await ExpectState(products, "unchecked");

        await products.Locator("> .perm-row .mud-checkbox").ClickAsync();
        await ExpectState(products, "checked");
        await ExpectState(add, "checked");
        await ExpectState(Action("Products", "Delete (archive) product"), "checked");

        await add.Locator(".mud-checkbox").ClickAsync();
        await ExpectState(add, "unchecked");
        await ExpectState(products, "mixed");

        // From mixed, the page checkbox ticks everything; a further click clears everything.
        await products.Locator("> .perm-row .mud-checkbox").ClickAsync();
        await ExpectState(products, "checked");
        await ExpectState(add, "checked");
        await products.Locator("> .perm-row .mud-checkbox").ClickAsync();
        await ExpectState(products, "unchecked");
        await ExpectState(add, "unchecked");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task EditRole_ChangesPermissions_AndTheyPersist()
    {
        await LoginAsAdminAsync();
        var name = $"E2E Edit {Guid.NewGuid().ToString("N")[..8]}";
        await GotoAppAsync("roles-manager");

        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New Role" }).ClickAsync();
        await FillFieldAsync("Role name", name);
        await Action("Products", "View product list").Locator(".mud-checkbox").ClickAsync();
        await Save();

        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = name });
        var edit = row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Edit permissions" });
        await edit.ClickAsync();
        await ExpectState(Action("Products", "View product list"), "checked");
        await ExpectState(Group("Products"), "mixed");

        await Action("Products", "Edit product (everything, cost included)").Locator(".mud-checkbox").ClickAsync();
        await Action("Products", "View product list").Locator(".mud-checkbox").ClickAsync();
        await Save();
        await Assertions.Expect(Group("Products")).ToHaveCountAsync(0);

        await edit.ClickAsync();
        await ExpectState(Action("Products", "Edit product (everything, cost included)"), "checked");
        await ExpectState(Action("Products", "View product list"), "unchecked");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task EditRole_Rename_ShowsNewNameInList()
    {
        await LoginAsAdminAsync();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        await GotoAppAsync("roles-manager");

        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New Role" }).ClickAsync();
        await FillFieldAsync("Role name", $"E2E Before {stamp}");
        await Save();

        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = $"E2E Before {stamp}" });
        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Edit permissions" }).ClickAsync();
        await Assertions.Expect(Field("Role name")).ToHaveValueAsync($"E2E Before {stamp}");
        await FillFieldAsync("Role name", $"E2E After {stamp}");
        await Save();

        await Assertions.Expect(Page.Locator(".mud-table-body")).ToContainTextAsync($"E2E After {stamp}",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(row).ToHaveCountAsync(0);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task AdministratorRole_CannotBeEdited()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("roles-manager");
        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = "Always has every permission" });
        await Assertions.Expect(row).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Edit permissions" })).ToHaveCountAsync(0);
    }

    /// <summary>
    /// Deleting asks first, and a role someone still has is kept, naming them. A role with permissions
    /// could never be deleted before (its permission rows blocked it) while the page said it was.
    /// </summary>
    [Fact]
    public async Task DeleteRole_AsksFirst_AndKeepsARoleSomeoneHas()
    {
        await LoginAsAdminAsync();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var name = $"E2E Delete {stamp}";
        var created = await Page.APIRequest.PostAsync("/api/roles", new APIRequestContextOptions
        {
            DataObject = new { name, pages = new[] { "Create New Sale", "Product List Page" } }
        });
        Assert.True(created.Ok, await created.TextAsync());
        var roleId = (await created.JsonAsync())!.Value.GetProperty("id").GetString();
        var user = await Page.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email = $"holder-{stamp}@example.com", firstName = "Holder", lastName = stamp, password = "Staff#Pass12", roleIds = new[] { roleId }, requirePasswordChange = false }
        });
        Assert.True(user.Ok, await user.TextAsync());
        var userId = (await user.JsonAsync())!.Value.GetProperty("id").GetString();

        await GotoAppAsync("roles-manager");
        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = name });
        var bin = row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Delete role" });
        var dialog = Page.Locator(".mud-dialog");
        var visible = new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs };

        // Cancel leaves it alone.
        await bin.ClickAsync();
        await Assertions.Expect(dialog).ToContainTextAsync($"Delete {name}?");
        await ShotAsync("role-delete-ask.png");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel" }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await Assertions.Expect(row).ToHaveCountAsync(1);

        // Someone has it: kept with its permissions, and the page says who.
        await bin.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Delete", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.GetByText($"{name} wasn't deleted because Holder {stamp} still has it.")).ToBeVisibleAsync(visible);
        await Assertions.Expect(Page.GetByText("Role deleted.")).ToHaveCountAsync(0);
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await ShotAsync("role-delete-kept.png");
        var kept = await Page.APIRequest.GetAsync($"/api/roles/{roleId}");
        Assert.Equal(2, (await kept.JsonAsync())!.Value.GetProperty("selectedPages").GetArrayLength());

        // Nobody has it any more: deleted, permissions and all.
        var cleared = await Page.APIRequest.PostAsync($"/api/users/{userId}/roles", new APIRequestContextOptions { DataObject = new { roleIds = Array.Empty<string>() } });
        Assert.True(cleared.Ok, await cleared.TextAsync());
        await bin.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Delete", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.GetByText("Role deleted.")).ToBeVisibleAsync(visible);
        await Assertions.Expect(row).ToHaveCountAsync(0);
        await Assertions.Expect(Page.GetByText("wasn't deleted")).ToHaveCountAsync(0);
        Assert.Equal(404, (await Page.APIRequest.GetAsync($"/api/roles/{roleId}")).Status);
        await AssertNoBlazorErrorAsync();
    }

    private async Task ShotAsync(string file)
    {
        var shots = Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(shots, file) });
    }

    /// <summary>
    /// A role without "Open the dashboard" signs in to its first page (Sell here), has no Dashboard
    /// link, is sent on when it opens "/" or taps the logo, and can't read the dashboard's figures.
    /// </summary>
    [Fact]
    public async Task RoleWithoutDashboard_StartsOnSell_AndCannotOpenTheDashboard()
    {
        const string password = "Staff#Pass12";
        var stamp = Guid.NewGuid().ToString("N")[..8];
        await LoginAsAdminAsync();
        var created = await Page.APIRequest.PostAsync("/api/roles", new APIRequestContextOptions
        {
            DataObject = new { name = $"E2E Staff {stamp}", pages = new[] { "Create New Sale", "Product List Page", "Shipment List" } }
        });
        Assert.True(created.Ok, await created.TextAsync());
        var roleId = (await created.JsonAsync())!.Value.GetProperty("id").GetString();
        var email = $"staff-{stamp}@example.com";
        var user = await Page.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email, firstName = "Staff", lastName = "Tester", password, roleIds = new[] { roleId }, requirePasswordChange = false }
        });
        Assert.True(user.Ok, await user.TextAsync());

        await Context.ClearCookiesAsync();
        await LoginAsync(email, password);
        await Page.WaitForURLAsync("**/sell", new PageWaitForURLOptions { Timeout = BootTimeoutMs });
        await WaitForInteractiveAsync();
        await Assertions.Expect(Page.Locator(".sidebar .nav-link", new PageLocatorOptions { HasTextString = "Dashboard" })).ToHaveCountAsync(0);
        await Assertions.Expect(Page.Locator(".sidebar .nav-link", new PageLocatorOptions { HasTextString = "Sell" })).ToHaveCountAsync(1);

        // Inside the app (the logo) and by address.
        await GotoAppAsync("products");
        await Page.Locator("a.brand").First.ClickAsync();
        await Page.WaitForURLAsync("**/sell", new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Page.GotoAsync("/");
        await Page.WaitForURLAsync("**/sell", new PageWaitForURLOptions { Timeout = BootTimeoutMs });
        await WaitForInteractiveAsync();
        await AssertNoBlazorErrorAsync();
        var shots = Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(shots)) await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(shots, "staff-start.png") });

        Assert.Equal(403, (await Page.APIRequest.GetAsync("/api/dashboard")).Status);
        Assert.Equal(403, (await Page.APIRequest.GetAsync("/api/dashboard/day")).Status);
    }

    private ILocator Group(string label) => Page.Locator($".perm-root > [data-node='{label}']");

    private ILocator Action(string group, string label) => Group(group).Locator($"[data-node='{label}']");

    private Task Save() => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save", Exact = true }).ClickAsync();

    private static Task ExpectState(ILocator node, string state) =>
        Assertions.Expect(node).ToHaveAttributeAsync("data-state", state, new LocatorAssertionsToHaveAttributeOptions { Timeout = UiTimeoutMs });
}
