using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// A staff account created by an administrator starts on a temporary password: the first sign-in
/// shows only "Choose your own password", every other API is refused until they do, and afterwards
/// the app opens normally. An admin password reset does the same again.
/// </summary>
public class StaffPasswordTests : BlazorTestBase
{
    public StaffPasswordTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static string? ShotDir => Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");

    private ILocator Exact(string label) => Page.GetByLabel(label, new PageGetByLabelOptions { Exact = true }).First;

    [Fact]
    public async Task NewStaff_MustChooseOwnPassword_BeforeUsingTheApp()
    {
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var email = $"staff-{stamp}@example.com";
        const string temporary = "password123" /* prefilled */;
        const string chosen = "MyOwn#Pass9";

        // Admin adds the staff member with a temporary password ("ask them to change it" is ticked by default).
        await LoginAsAdminAsync();
        await GotoAppAsync("users-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add user" }).ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await FillFieldAsync(Exact("Email"), email);
        await FillFieldAsync(Exact("First name"), "Ana");
        await FillFieldAsync(Exact("Last name (optional)"), $"Staff {stamp}");
        await Assertions.Expect(Exact("Temporary password")).ToHaveValueAsync(temporary);
        await Assertions.Expect(Exact("Temporary password")).ToHaveAttributeAsync("type", "text");
        await dialog.GetByText("User", new LocatorGetByTextOptions { Exact = true }).ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Add user" }).ClickAsync();
        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = email });
        await Assertions.Expect(row).ToContainTextAsync("Temporary password", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        if (!string.IsNullOrEmpty(ShotDir))
        {
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "users-list.png") });
        }

        // As a password they'd keep, it breaks the rules and is refused.
        var kept = await Page.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email = $"kept-{stamp}@example.com", firstName = "Kept", password = temporary, requirePasswordChange = false }
        });
        Assert.Equal(400, kept.Status);

        // First sign-in: only the change-password screen, and the API refuses everything else.
        await Context.ClearCookiesAsync();
        await LoginAsync(email, temporary);
        await WaitForInteractiveAsync();
        await Assertions.Expect(Page.Locator("#forcedPasswordChange")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".sidebar")).ToHaveCountAsync(0);
        Assert.Equal(403, (await Page.APIRequest.GetAsync("/api/account/profile")).Status);
        Assert.Equal(200, (await Page.APIRequest.GetAsync("/api/account/me")).Status);

        // Going to another page doesn't get round it.
        await GotoAppAsync("account/settings");
        await Assertions.Expect(Page.Locator("#forcedPasswordChange")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

        if (!string.IsNullOrEmpty(ShotDir))
        {
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "desktop-choose-password.png") });
            await Page.SetViewportSizeAsync(390, 844);
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, "phone-choose-password.png") });
            await Page.SetViewportSizeAsync(1280, 900);
        }

        // Keeping the temporary password is refused.
        await FillFieldAsync(Exact("Temporary password"), temporary);
        await FillFieldAsync(Exact("New password"), temporary);
        await FillFieldAsync(Exact("Confirm new password"), temporary);
        await Page.Locator("#forcedPasswordSave").ClickAsync();
        await Assertions.Expect(Page.Locator("#forcedPasswordError")).ToContainTextAsync("different", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        await FillFieldAsync(Exact("New password"), chosen);
        await FillFieldAsync(Exact("Confirm new password"), chosen);
        await Page.Locator("#forcedPasswordSave").ClickAsync();
        await Assertions.Expect(Page.Locator(".sidebar")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = BootTimeoutMs });
        await WaitForInteractiveAsync();
        await Assertions.Expect(Page.Locator("#forcedPasswordChange")).ToHaveCountAsync(0);
        Assert.Equal(200, (await Page.APIRequest.GetAsync("/api/account/profile")).Status);
        await AssertNoBlazorErrorAsync();

        // Next sign-in with their own password goes straight in.
        await Context.ClearCookiesAsync();
        await LoginAsync(email, chosen);
        await WaitForInteractiveAsync();
        await Assertions.Expect(Page.Locator(".sidebar")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("#forcedPasswordChange")).ToHaveCountAsync(0);

        // An admin reset gives them a temporary password again.
        await Context.ClearCookiesAsync();
        await LoginAsAdminAsync();
        await GotoAppAsync("users-admin");
        await Assertions.Expect(row).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(row).Not.ToContainTextAsync("Temporary password");
        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Reset password" }).ClickAsync();
        await Assertions.Expect(Exact("Temporary password")).ToHaveValueAsync(temporary);
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Reset password" }).ClickAsync();
        await Assertions.Expect(row).ToContainTextAsync("Temporary password", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        await Context.ClearCookiesAsync();
        await LoginAsync(email, temporary);
        await WaitForInteractiveAsync();
        await Assertions.Expect(Page.Locator("#forcedPasswordChange")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
    }
}
