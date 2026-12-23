using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

public class BlazorAdminTests : BlazorTestBase
{
    public BlazorAdminTests(MercuriusCollectionFixture fixture) : base(fixture) { }


    private ILocator Rows => Page.Locator(".mud-table-body tr.mud-table-row");

    [Fact]
    public async Task AuditTrail_FiltersByAction_AndShowsEntryDetails()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("audit-trail");
        await Rows.First.WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });

        await SelectOptionAsync("Action", "LoginSucceeded");
        await Assertions.Expect(Rows.First).ToContainTextAsync("LoginSucceeded", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        await Rows.First.ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await Assertions.Expect(dialog).ToContainTextAsync("LoginSucceeded");
        await Assertions.Expect(dialog).ToContainTextAsync(TestServerFixture.AdminEmail);
        // The action bar's Close (the corner X is labelled "Close" too).
        await dialog.Locator(".mud-dialog-actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>The raw SQL console was removed (2026-12): no page, no endpoint, old links land on Settings.</summary>
    [Fact]
    public async Task DataQuery_IsGone()
    {
        await LoginAsAdminAsync();

        await GotoAppAsync("settings");
        var content = Page.Locator("article.content");
        await Assertions.Expect(content.GetByText("Audit Trail", new LocatorGetByTextOptions { Exact = true }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(content.GetByText("Data Query", new LocatorGetByTextOptions { Exact = true })).ToHaveCountAsync(0);

        foreach (var oldUrl in new[] { "/data-query", "/DataQuery" })
        {
            await Page.GotoAsync(oldUrl);
            await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/settings", new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        }

        // Even the platform admin (who held the permission) gets nothing from the old endpoint.
        var api = await Page.APIRequest.PostAsync("/api/admin/data-query", new APIRequestContextOptions
        {
            DataObject = new { apiKey = "local-dev-only-key-not-a-secret", sql = "SELECT 1" }
        });
        Assert.True(api.Status is 404 or 405, $"data-query returned {api.Status}");

        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task DownloadsAndBackupsPages_Load()
    {
        await LoginAsAdminAsync();

        await GotoAppAsync("install");
        await Assertions.Expect(Page.Locator("#installCard")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        // The Windows/Android app cards show even before anything is published to this server.
        await Assertions.Expect(Page.Locator("#appDownloads")).ToContainTextAsync("Mercurius for Windows");
        await Assertions.Expect(Page.Locator("#appDownloads")).ToContainTextAsync("Not published to this server yet");
        // The paused native apps are still downloadable, under their own panel (the old /downloads address too).
        await GotoAppAsync("downloads");
        await Page.GetByText("Older native apps").ClickAsync();
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("Setting up a Windows terminal", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync("Setting up an Android device");

        // On SQLite daily snapshots exist and are listed (SQL Server has its own backups, and no page for them).
        if (!Fixture.Server.OnSqlServer)
        {
            await GotoAppAsync("database-backups");
            await Assertions.Expect(Page.Locator("article.content table")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        }

        // The seed admin holds Database Administrator, which carries Server Logs.
        await GotoAppAsync("logs");
        await Assertions.Expect(Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Clear all logs" }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// A platform admin creates a tenant; its own admin can then sign in to a separate, empty
    /// business — but isn't a platform admin, so the Tenants page says "no access" (rather than
    /// bouncing to the login page, which would loop) and isn't offered in the sidebar.
    /// </summary>
    [Fact]
    public async Task PlatformAdmin_CreatesTenant_WhoseAdminCantManageTenants()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var business = $"E2E Pharmacy {stamp}";
        var email = $"tenant-{stamp}@example.com";
        const string password = "Tenant@12345";

        await GotoAppAsync("platform-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New tenant" }).ClickAsync();
        await FillFieldAsync("Business name", business);
        await SelectOptionAsync("Business type", "Pharmacy");
        await FillFieldAsync("First branch", $"Branch {stamp}");
        await FillFieldAsync("Address", "12 Rizal Ave, Manila");
        await FillFieldAsync("Contact number", "0917 555 0101");
        await FillFieldAsync("Email (sign-in)", email);
        await FillFieldAsync("Password", password);
        // This test signs in as the new admin straight away, so no temporary password.
        await Page.GetByLabel("Ask them to choose their own password the first time they sign in").UncheckAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create tenant" }).ClickAsync();
        await Assertions.Expect(Rows.Filter(new LocatorFilterOptions { HasTextString = business })).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await Context.ClearCookiesAsync();
        await LoginAsync(email, password);

        // Its own, isolated business: its first branch, and none of the default tenant's products.
        await GotoAppAsync("products");
        await Assertions.Expect(Page.Locator("#branchSwitcher .branch-name")).ToHaveTextAsync($"Branch {stamp}", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByText("No products found.")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

        // The branch took over the address and number typed on the form, so its receipts print them.
        var me = (await (await Page.APIRequest.GetAsync("/api/account/me")).JsonAsync())!.Value;
        Assert.Equal("12 Rizal Ave, Manila", me.GetProperty("currentLocationAddress").GetString());
        Assert.Equal("0917 555 0101", me.GetProperty("currentLocationPhone").GetString());

        // A permission failure is challenged by the cookie auth handler (AccessDeniedPath in
        // Program.cs), so a full page load lands on the account area's "No access" page with the
        // attempted URL kept in ReturnUrl — not on a sign-in page, which is what would loop.
        await Page.GotoAsync("/platform-admin");
        var denied = Page.Locator("#accessDeniedMessage");
        await Assertions.Expect(denied).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = BootTimeoutMs });
        await Assertions.Expect(denied).ToContainTextAsync("You don't have access to that page.");
        Assert.Contains("/account/access-denied", Page.Url);
        Assert.Contains("ReturnUrl", Page.Url);

        // And the app doesn't offer Tenants to a non-platform admin: not in the sidebar, and not
        // among the Settings page's cards (where the platform admin reaches it).
        await GotoAppAsync("settings");
        await Assertions.Expect(Page.Locator("article.content").GetByText("My account", new LocatorGetByTextOptions { Exact = true }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("article.content").GetByText("Tenants", new LocatorGetByTextOptions { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(Page.Locator(".sidebar-nav").GetByText("Tenants", new LocatorGetByTextOptions { Exact = true })).ToHaveCountAsync(0);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// Data Query, Database Backups and Server Logs reach every tenant's data, so they belong to the
    /// Database Administrator role, not Administrator: a new tenant's admin is neither offered nor
    /// let into them, and can't grant itself that role. It is also created active, so it appears in
    /// its own Users list.
    /// </summary>
    [Fact]
    public async Task TenantAdmin_HasNoDatabaseTools_AndCantGrantDatabaseRole()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var email = $"tenant-db-{stamp}@example.com";
        const string password = "Tenant@12345";

        await GotoAppAsync("platform-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New tenant" }).ClickAsync();
        await FillFieldAsync("Business name", $"E2E Pharmacy {stamp}");
        await SelectOptionAsync("Business type", "Pharmacy");
        await FillFieldAsync("First branch", $"Branch {stamp}");
        await FillFieldAsync("Address", "12 Rizal Ave, Manila");
        await FillFieldAsync("Contact number", "0917 555 0101");
        await FillFieldAsync("Email (sign-in)", email);
        await FillFieldAsync("Password", password);
        // This test signs in as the new admin straight away, so no temporary password.
        await Page.GetByLabel("Ask them to choose their own password the first time they sign in").UncheckAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create tenant" }).ClickAsync();
        await Assertions.Expect(Rows.Filter(new LocatorFilterOptions { HasTextString = $"E2E Pharmacy {stamp}" })).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await Context.ClearCookiesAsync();
        await LoginAsync(email, password);

        await GotoAppAsync("settings");
        var content = Page.Locator("article.content");
        await Assertions.Expect(content.GetByText("Audit Trail", new LocatorGetByTextOptions { Exact = true }))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(content.GetByText("Data Query", new LocatorGetByTextOptions { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(content.GetByText("Database Backups", new LocatorGetByTextOptions { Exact = true })).ToHaveCountAsync(0);
        await Assertions.Expect(content.GetByText("Logs", new LocatorGetByTextOptions { Exact = true })).ToHaveCountAsync(0);

        var backups = await Page.APIRequest.GetAsync("/api/admin/backups");
        Assert.True(backups.Status is 401 or 403, $"backups returned {backups.Status}");
        var logs = await Page.APIRequest.GetAsync("/api/logs");
        Assert.True(logs.Status is 401 or 403, $"logs returned {logs.Status}");

        // Granting itself Database Administrator is refused.
        var users = await (await Page.APIRequest.GetAsync("/api/users")).JsonAsync();
        var myId = users!.Value.GetProperty("items").EnumerateArray()
            .First(u => u.GetProperty("isCurrentUser").GetBoolean()).GetProperty("id").GetString();
        var roles = await (await Page.APIRequest.GetAsync("/api/roles")).JsonAsync();
        var roleIds = roles!.Value.GetProperty("items").EnumerateArray()
            .Where(r => r.GetProperty("name").GetString() is "Administrator" or "Database Administrator")
            .Select(r => r.GetProperty("id").GetString()).ToArray();
        var assign = await Page.APIRequest.PostAsync($"/api/users/{myId}/roles", new APIRequestContextOptions
        {
            DataObject = new { roleIds }
        });
        Assert.Equal(403, assign.Status);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// Clicking a tenant's name opens its details (read-only, with Edit and Close); Edit turns the
    /// dialog into a form, and saving updates both the dialog and the list.
    /// </summary>
    [Fact]
    public async Task PlatformAdmin_TenantDetails_ShowAndEdit()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var business = $"E2E Details Pharmacy {stamp}";

        await GotoAppAsync("platform-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New tenant" }).ClickAsync();
        await FillFieldAsync("Business name", business);
        await SelectOptionAsync("Business type", "Pharmacy");
        await FillFieldAsync("First branch", $"Branch {stamp}");
        await FillFieldAsync("Address", "1 Old Street");
        await FillFieldAsync("Contact number", "0917 000 0000");
        await FillFieldAsync("Email (sign-in)", $"details-{stamp}@example.com");
        await FillFieldAsync("Password", "Tenant@12345");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create tenant" }).ClickAsync();

        var link = Page.Locator("button.tenant-link", new PageLocatorOptions { HasTextString = business });
        await link.ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs });
        var dialog = Page.Locator(".mud-dialog");
        await Assertions.Expect(dialog).ToContainTextAsync("1 Old Street", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(dialog).ToContainTextAsync("0917 000 0000");
        await Assertions.Expect(dialog.Locator(".mud-dialog-actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true })).ToBeVisibleAsync();

        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Edit", Exact = true }).ClickAsync();
        await FillFieldAsync(Page.Locator("#tenantAddress"), "99 New Avenue, Cebu");
        await FillFieldAsync(Page.Locator("#tenantContact"), "0918 123 4567");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save changes" }).ClickAsync();

        // Back to the read-only view, showing the saved values.
        await Assertions.Expect(dialog).ToContainTextAsync("99 New Avenue, Cebu", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(dialog).ToContainTextAsync("0918 123 4567");
        await dialog.Locator(".mud-dialog-actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        // The list reloaded with the new contact number.
        await Assertions.Expect(Rows.Filter(new LocatorFilterOptions { HasTextString = business })).ToContainTextAsync("0918 123 4567",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// The sidebar's branch switcher moves the user to another branch (the classic header's
    /// location selector), and the page reloads showing the new one.
    /// </summary>
    [Fact]
    public async Task BranchSwitcher_SwitchesToAnotherBranch()
    {
        await LoginAsAdminAsync();
        var branch = $"E2E Branch {Stamp()}";

        await GotoAppAsync("locations");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add Location" }).ClickAsync();
        await FillFieldAsync("Branch name", branch);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add branch", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.Locator(".mud-table-body")).ToContainTextAsync(branch, new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        await GotoAppAsync("");
        var current = Page.Locator("#branchSwitcher .branch-name");
        await current.WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });
        var original = (await current.InnerTextAsync()).Trim();

        await SwitchBranchAsync(branch);
        await Assertions.Expect(current).ToHaveTextAsync(branch, new LocatorAssertionsToHaveTextOptions { Timeout = BootTimeoutMs });

        // Put this user back where it was, so later tests work in the usual branch.
        await SwitchBranchAsync(original);
        await Assertions.Expect(current).ToHaveTextAsync(original, new LocatorAssertionsToHaveTextOptions { Timeout = BootTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    private async Task SwitchBranchAsync(string name)
    {
        await Page.Locator("#branchSwitcher").ClickAsync();
        // Switching force-reloads the page. The prerendered sidebar already shows the new branch,
        // but its switcher button does nothing until WebAssembly takes over, so a second switch
        // clicked before then never opens the list. Wait for the reload itself (the old page is
        // still interactive until it goes), then for the new page to become interactive.
        var reloaded = new TaskCompletionSource();
        void OnLoad(object? sender, IPage page) => reloaded.TrySetResult();
        Page.Load += OnLoad;
        try
        {
            await Page.Locator(".branch-option").Filter(new LocatorFilterOptions { HasTextString = name }).ClickAsync();
            await reloaded.Task.WaitAsync(TimeSpan.FromMilliseconds(BootTimeoutMs));
        }
        finally
        {
            Page.Load -= OnLoad;
        }
        await WaitForInteractiveAsync();
    }
}
