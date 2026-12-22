using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// Staff without an email sign in as business\username: the platform admin sets the business's
/// sign-in name, its administrator adds staff by username, and two businesses can have the same one.
/// </summary>
public class UsernameSignInTests : BlazorTestBase
{
    private const string OwnerPassword = "Owner#Pass1";
    private const string Temporary = "Welcome@2026";
    private const string Chosen = "MyOwn#Pass9";

    public UsernameSignInTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static string? ShotDir => Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");

    private ILocator Exact(string label) => Page.GetByLabel(label, new PageGetByLabelOptions { Exact = true }).First;

    private async Task ShootAsync(string name)
    {
        if (!string.IsNullOrEmpty(ShotDir)) await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, name) });
    }

    private async Task<(int Id, string Email, string? SignInName)> CreateTenantAsync(string name)
    {
        var email = $"owner-{Guid.NewGuid():N}@example.com";
        var response = await Page.APIRequest.PostAsync("/api/platform/tenants", new APIRequestContextOptions
        {
            DataObject = new { tenantName = name, firstLocationName = "Main", adminEmail = email, adminPassword = OwnerPassword, requirePasswordChange = false }
        });
        Assert.True(response.Ok, await response.TextAsync());
        var json = (await response.JsonAsync())!.Value;
        return (json.GetProperty("id").GetInt32(), email, json.GetProperty("signInName").GetString());
    }

    private async Task<IAPIResponse> AddByUsernameAsync(string username) =>
        await Page.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { username, firstName = "Ghen", password = Temporary, requirePasswordChange = false }
        });

    private async Task<IAPIResponse> AppLoginAsync(string typed, string password) =>
        await Page.APIRequest.PostAsync("/api/auth/login", new APIRequestContextOptions { DataObject = new { email = typed, password } });

    private async Task<IAPIResponse> SetSignInNameAsync(int tenantId, string name, string signInName) =>
        await Page.APIRequest.PutAsync($"/api/platform/tenants/{tenantId}", new APIRequestContextOptions { DataObject = new { name, signInName } });

    private async Task SwitchToAsync(string signIn, string password)
    {
        await Context.ClearCookiesAsync();
        await LoginAsync(signIn, password);
    }

    [Fact]
    public async Task Staff_AreAddedByUsername_AndSignInWithBusinessBackslashUsername()
    {
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var business = $"pnb{stamp}";
        var name = $"Users Pharmacy {stamp}";

        // A new business gets a sign-in name made from its name; the platform admin changes it.
        await LoginAsAdminAsync();
        var tenant = await CreateTenantAsync(name);
        Assert.Equal($"userspharmacy{stamp}", tenant.SignInName);
        await GotoAppAsync("platform-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name }).ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Edit" }).ClickAsync();
        await Page.Locator("#tenantSignInName").FillAsync(business.ToUpperInvariant());
        await ShootAsync("tenant-sign-in-name.png");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save changes" }).ClickAsync();
        await Assertions.Expect(Page.Locator("#tenantSignInShown")).ToHaveTextAsync($@"{business}\username", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });

        // The business's administrator adds Ghen: a username, a first name, no email and no last name.
        await SwitchToAsync(tenant.Email, OwnerPassword);
        await GotoAppAsync("users-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add user" }).ClickAsync();
        await FillFieldAsync(Page.GetByRole(AriaRole.Textbox, new PageGetByRoleOptions { Name = "Username" }), "Ghen");
        await FillFieldAsync(Exact("First name"), "Ghen");
        await FillFieldAsync(Exact("Temporary password"), Temporary);
        await FillFieldAsync(Exact("Confirm password"), Temporary);
        await dialog.GetByText("Administrator", new LocatorGetByTextOptions { Exact = true }).ClickAsync();
        await Assertions.Expect(dialog).ToContainTextAsync($@"They sign in as {business}\ghen");
        await ShootAsync("add-user.png");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Add user" }).ClickAsync();
        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = $@"{business}\ghen" });
        await Assertions.Expect(row).ToContainTextAsync("Temporary password", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await ShootAsync("users-list.png");

        // The same username twice in one business, or one with a space, is refused.
        Assert.Equal(400, (await AddByUsernameAsync("GHEN")).Status);
        Assert.Equal(400, (await AddByUsernameAsync("ghen two")).Status);

        // First sign-in, typed the way a phone would: capitals and a forward slash.
        await Context.ClearCookiesAsync();
        await Page.GotoAsync("/account/login");
        await ShootAsync("sign-in.png");
        await LoginAsync($"{business.ToUpperInvariant()}/Ghen", Temporary);
        await WaitForInteractiveAsync();
        await FillFieldAsync(Exact("Temporary password"), Temporary);
        await FillFieldAsync(Exact("New password"), Chosen);
        await FillFieldAsync(Exact("Confirm new password"), Chosen);
        await Page.Locator("#forcedPasswordSave").ClickAsync();
        await Assertions.Expect(Page.Locator(".sidebar")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = BootTimeoutMs });

        // Account settings shows the sign-in, and saves without a last name.
        await GotoAppAsync("account/settings");
        await Assertions.Expect(Page.Locator("body")).ToContainTextAsync($@"Signed in as {business}\ghen", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save details" }).ClickAsync();
        await WaitForToastAsync();
        await AssertNoBlazorErrorAsync();

        // The audit trail says who it was.
        var audit = await (await Page.APIRequest.GetAsync("/api/audit-trail?pageSize=50")).TextAsync();
        Assert.Contains($@"{business}\\ghen", audit);

        // The installable app signs in the same way; a wrong password doesn't.
        var app = await AppLoginAsync($@"{business}\ghen", Chosen);
        Assert.Equal(200, app.Status);
        Assert.Equal($@"{business}\ghen", (await app.JsonAsync())!.Value.GetProperty("email").GetString());
        Assert.Equal(401, (await AppLoginAsync($@"{business}\ghen", "Wrong#Pass1")).Status);
        Assert.Equal(401, (await AppLoginAsync("ghen", Chosen)).Status);
    }

    [Fact]
    public async Task TwoBusinesses_CanBothHaveGhen_AndRenamingTheBusinessRenamesItsStaff()
    {
        var stamp = Guid.NewGuid().ToString("N")[..8];
        await LoginAsAdminAsync();
        var first = await CreateTenantAsync($"Same {stamp}");
        var second = await CreateTenantAsync($"Same {stamp}");
        Assert.Equal($"same{stamp}", first.SignInName);
        Assert.Equal($"same{stamp}2", second.SignInName);

        await SwitchToAsync(first.Email, OwnerPassword);
        Assert.Equal(200, (await AddByUsernameAsync("ghen")).Status);
        await SwitchToAsync(second.Email, OwnerPassword);
        Assert.Equal(200, (await AddByUsernameAsync("ghen")).Status);

        // Only the platform admin sets sign-in names, and one already taken is refused.
        Assert.False((await SetSignInNameAsync(first.Id, "Mine", $"mine{stamp}")).Ok);
        await SwitchToAsync(TestServerFixture.AdminEmail, TestServerFixture.AdminPassword);
        Assert.Equal(400, (await SetSignInNameAsync(first.Id, "Same", second.SignInName!)).Status);
        Assert.Equal(400, (await SetSignInNameAsync(first.Id, "Same", "")).Status);
        Assert.Equal(400, (await SetSignInNameAsync(first.Id, "Same", "has space")).Status);
        Assert.Equal(200, (await SetSignInNameAsync(first.Id, "Same", $"new{stamp}")).Status);

        Assert.Equal(200, (await AppLoginAsync($@"new{stamp}\ghen", Temporary)).Status);
        Assert.Equal(401, (await AppLoginAsync($@"same{stamp}\ghen", Temporary)).Status);
        Assert.Equal(200, (await AppLoginAsync($@"same{stamp}2\ghen", Temporary)).Status);
    }
}
