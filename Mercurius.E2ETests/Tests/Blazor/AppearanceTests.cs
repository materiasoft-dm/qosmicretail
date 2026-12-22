using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// "Choose your own password" sits in the middle of the screen over the background chosen in
/// Settings → Appearance (ready-made, or the business's own photo).
/// </summary>
public class AppearanceTests : BlazorTestBase
{
    public AppearanceTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static string? ShotDir => Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");

    private async Task ShootAsync(string name)
    {
        if (!string.IsNullOrEmpty(ShotDir))
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, name + ".png") });
    }

    private async Task ChooseAsync(string key)
    {
        await Page.Locator($"[data-background='{key}']").ClickAsync();
        await Assertions.Expect(Page.Locator($"[data-testid='background-preview'] .backdrop-{key}")).ToHaveCountAsync(1);
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        await Page.Locator("#saveBackground").ClickAsync();
        // Nothing left to save once the server has it.
        await Assertions.Expect(Page.Locator("#saveBackground")).ToBeDisabledAsync(new LocatorAssertionsToBeDisabledOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".mud-snackbar").Filter(new LocatorFilterOptions { HasText = "Background saved" }).First).ToBeVisibleAsync();
    }

    private async Task AssertCardCenteredAsync(int width, int height)
    {
        await Page.SetViewportSizeAsync(width, height);
        var card = await Page.Locator(".forced-password-card").BoundingBoxAsync();
        Assert.NotNull(card);
        Assert.InRange(card.X + card.Width / 2, width / 2f - 10, width / 2f + 10);
        Assert.InRange(card.Y + card.Height / 2, height / 2f - 10, height / 2f + 10);
        var backdrop = await Page.Locator("#forcedPasswordChange .backdrop").BoundingBoxAsync();
        Assert.NotNull(backdrop);
        Assert.InRange(backdrop.Width, width - 20, width);
        Assert.True(backdrop.Height >= height - 1);
    }

    private async Task SignInAsStaffAsync(string email)
    {
        await Context.ClearCookiesAsync();
        await LoginAsync(email, "password123");
        await WaitForInteractiveAsync();
        await Assertions.Expect(Page.Locator("#forcedPasswordChange")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
    }

    [Fact]
    public async Task PasswordScreen_IsCentered_OverTheChosenBackground()
    {
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var email = $"look-{stamp}@example.com";
        await LoginAsAdminAsync();
        var created = await Page.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email, firstName = "Ana", password = "password123", requirePasswordChange = true }
        });
        Assert.True(created.Ok, await created.TextAsync());

        // Before anything is chosen: the default.
        await SignInAsStaffAsync(email);
        await Assertions.Expect(Page.Locator("#forcedPasswordChange .backdrop-pharmacy")).ToHaveCountAsync(1);
        await AssertCardCenteredAsync(1280, 900);
        await AssertCardCenteredAsync(1920, 1030);
        await ShootAsync("desktop-pharmacy");
        await AssertCardCenteredAsync(390, 844);
        await ShootAsync("phone-pharmacy");
        await Page.SetViewportSizeAsync(1280, 900);
        // Staff can't change it.
        Assert.Equal(403, (await Page.APIRequest.GetAsync("/api/admin/appearance")).Status);

        // A ready-made one.
        await Context.ClearCookiesAsync();
        await LoginAsAdminAsync();
        await GotoAppAsync("appearance");
        await ShootAsync("settings-default");
        await ChooseAsync("aurora");
        await ShootAsync("settings-aurora");
        await SignInAsStaffAsync(email);
        await Assertions.Expect(Page.Locator("#forcedPasswordChange .backdrop-aurora")).ToHaveCountAsync(1);
        await AssertCardCenteredAsync(1920, 1030);
        await ShootAsync("desktop-aurora");
        await Page.SetViewportSizeAsync(1280, 900);

        // Their own photo (made in the page: any real picture will do).
        await Context.ClearCookiesAsync();
        await LoginAsAdminAsync();
        await GotoAppAsync("appearance");
        var png = await Page.EvaluateAsync<string>(@"() => {
            const c = document.createElement('canvas'); c.width = 1600; c.height = 900;
            const g = c.getContext('2d'); const l = g.createLinearGradient(0, 0, 1600, 900);
            l.addColorStop(0, '#fde68a'); l.addColorStop(1, '#0f766e'); g.fillStyle = l; g.fillRect(0, 0, 1600, 900);
            return c.toDataURL('image/png').split(',')[1]; }");
        await Page.SetInputFilesAsync("input[type=file]", new FilePayload { Name = "shop.png", MimeType = "image/png", Buffer = Convert.FromBase64String(png) });
        await Assertions.Expect(Page.Locator("[data-testid='background-preview'] .backdrop-photo img")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await SaveAsync();
        await ShootAsync("settings-photo");
        await SignInAsStaffAsync(email);
        var photo = Page.Locator("#forcedPasswordChange .backdrop-photo img");
        await Assertions.Expect(photo).ToHaveCountAsync(1);
        await Assertions.Expect(photo).ToHaveJSPropertyAsync("naturalWidth", 1600);
        await AssertCardCenteredAsync(1920, 1030);
        await ShootAsync("desktop-photo");
        await Page.SetViewportSizeAsync(1280, 900);

        // Something that isn't a picture is refused, whatever it's called.
        await Context.ClearCookiesAsync();
        await LoginAsAdminAsync();
        var form = Context.APIRequest.CreateFormData();
        form.Set("file", new FilePayload { Name = "x.png", MimeType = "image/png", Buffer = System.Text.Encoding.UTF8.GetBytes("<html>not a picture</html>") });
        Assert.Equal(400, (await Page.APIRequest.PostAsync("/api/admin/appearance/photo", new APIRequestContextOptions { Multipart = form })).Status);

        // Back to the default for the other tests; the photo stays available to choose again.
        await GotoAppAsync("appearance");
        await ChooseAsync("pharmacy");
        await Assertions.Expect(Page.Locator("[data-background='photo']")).ToHaveCountAsync(1);
        await AssertNoBlazorErrorAsync();
    }
}
