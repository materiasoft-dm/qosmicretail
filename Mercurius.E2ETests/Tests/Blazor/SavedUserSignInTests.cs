using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// The saved-users sign-in screen: people who signed in on this device with their password are shown
/// with their picture or initials, and get in with a PIN (set in Account settings) or their password.
/// </summary>
public class SavedUserSignInTests : BlazorTestBase
{
    private const string Password = "Staff#Pass1";
    private const string Pin = "2580";

    public SavedUserSignInTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static string? ShotDir => Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR");

    private static readonly LocatorAssertionsToBeVisibleOptions Visible = new() { Timeout = UiTimeoutMs };

    private ILocator Exact(string label) => Page.GetByLabel(label, new PageGetByLabelOptions { Exact = true }).First;
    private ILocator Person(string name) => Page.Locator("#savedPeople .signin-person").Filter(new LocatorFilterOptions { HasTextString = name });

    private async Task ShootAsync(string name)
    {
        if (string.IsNullOrEmpty(ShotDir)) return;
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, $"desktop-{name}.png") });
        await Page.SetViewportSizeAsync(390, 844);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ShotDir, $"phone-{name}.png") });
        await Page.SetViewportSizeAsync(1280, 720);
    }

    // As the signed-in administrator. Returns the new user's id.
    private async Task<string> AddStaffAsync(string email, string first, string last)
    {
        var response = await Page.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email, firstName = first, lastName = last, password = Password, requirePasswordChange = false }
        });
        Assert.True(response.Ok, await response.TextAsync());
        return (await response.JsonAsync())!.Value.GetProperty("id").GetString()!;
    }

    private async Task SignOutAsync()
    {
        await GotoAppAsync("account/settings");
        await Page.Locator("#userMenu").ClickAsync();
        await Page.Locator("#logoutButton").ClickAsync();
        await Page.WaitForURLAsync(url => url.Contains(LoginPath), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
    }

    private async Task SetPinThroughSettingsAsync(string pin)
    {
        await GotoAppAsync("account/settings");
        await Page.Locator("#pinSettings .mud-switch").ClickAsync();
        await FillFieldAsync(Exact("New PIN"), pin);
        await FillFieldAsync(Exact("Confirm new PIN"), pin);
        await FillFieldAsync(Exact("Your password"), Password);
        await Page.Locator("#savePin").ClickAsync();
        await Assertions.Expect(Page.Locator("#pinSettings")).ToContainTextAsync("PIN is on", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
    }

    private async Task EnterPinAsync(string pin)
    {
        await Page.Locator("#pin").FillAsync(pin);
        await Page.Locator("#savedSubmit").ClickAsync();
    }

    private Task WaitSignedInAsync() =>
        Page.WaitForURLAsync(url => !url.Contains(LoginPath), new PageWaitForURLOptions { Timeout = 30000 });

    private async Task<byte[]> PictureAsync(string colour) => Convert.FromBase64String(await Page.EvaluateAsync<string>(
        @"colour => { const c = document.createElement('canvas'); c.width = 900; c.height = 1200; const x = c.getContext('2d');
            x.fillStyle = colour; x.fillRect(0, 0, 900, 1200); x.fillStyle = '#fde68a'; x.beginPath(); x.arc(450, 480, 210, 0, 7); x.fill();
            x.beginPath(); x.arc(450, 1080, 380, 0, 7); x.fill(); return c.toDataURL('image/png').split(',')[1]; }", colour));

    [Fact]
    public async Task SavedPeople_SignInWithPinOrPassword_AndTheAdminOrStaffSetsThePhoto()
    {
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var ana = $"Ana {stamp}";
        var ben = $"Ben {stamp}";
        var anaEmail = $"ana-{stamp}@example.com";
        var benEmail = $"ben-{stamp}@example.com";

        // A device nobody has signed in on: the username and password form, as before.
        await Page.GotoAsync(LoginPath);
        await Assertions.Expect(Page.Locator("#email")).ToBeVisibleAsync();
        await Assertions.Expect(Page.Locator("#savedPeople")).ToHaveCountAsync(0);

        // The administrator adds two people and uploads Ana's photo for her.
        await LoginAsAdminAsync();
        await AddStaffAsync(anaEmail, "Ana", stamp);
        await AddStaffAsync(benEmail, "Ben", stamp);
        await GotoAppAsync("users-admin");
        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = anaEmail });
        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Photo" }).ClickAsync();
        await Page.SetInputFilesAsync(".mud-dialog input[type=file]", new FilePayload { Name = "ana.png", MimeType = "image/png", Buffer = await PictureAsync("#0f766e") });
        await Assertions.Expect(Page.Locator(".mud-dialog .person-avatar img")).ToBeVisibleAsync(Visible);
        await ShootAsync("admin-photo");
        await Page.Locator(".mud-dialog").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true }).Last.ClickAsync();
        await Assertions.Expect(row.Locator(".person-avatar img")).ToBeVisibleAsync(Visible);

        // Ana signs in and turns on a PIN; an easy one and a wrong password are refused.
        await Context.ClearCookiesAsync();
        await LoginAsync(anaEmail, Password);
        await GotoAppAsync("account/settings");
        await Page.Locator("#pinSettings .mud-switch").ClickAsync();
        await FillFieldAsync(Exact("New PIN"), "1234");
        await FillFieldAsync(Exact("Confirm new PIN"), "1234");
        await FillFieldAsync(Exact("Your password"), Password);
        await Page.Locator("#savePin").ClickAsync();
        await Assertions.Expect(Page.Locator("#pinError")).ToContainTextAsync("easy to guess");
        Assert.Equal(400, (await Page.APIRequest.PostAsync("/api/account/pin", new APIRequestContextOptions { DataObject = new { pin = "1234", currentPassword = Password } })).Status);
        Assert.Equal(400, (await Page.APIRequest.PostAsync("/api/account/pin", new APIRequestContextOptions { DataObject = new { pin = Pin, currentPassword = "Wrong#Pass1" } })).Status);
        await SetPinThroughSettingsAsync(Pin);
        await ShootAsync("account-settings");
        await AssertNoBlazorErrorAsync();

        // Signing out shows her on the sign-in screen; Ben signs in the usual way and is added.
        await SignOutAsync();
        await Assertions.Expect(Person(ana).Locator("img")).ToBeVisibleAsync(Visible);
        await Page.Locator("#useForm").ClickAsync();
        await Page.Locator("#email").FillAsync(benEmail);
        await Page.Locator("#password").FillAsync(Password);
        await Page.Locator("#loginSubmit").ClickAsync();
        await WaitSignedInAsync();

        // Ben uploads his own photo: the top bar shows it at once, and only a picture is accepted.
        await GotoAppAsync("account/settings");
        await Page.SetInputFilesAsync(".person-photo-editor input[type=file]", new FilePayload { Name = "ben.png", MimeType = "image/png", Buffer = await PictureAsync("#7c3aed") });
        await Assertions.Expect(Page.Locator("#userMenu .person-avatar img")).ToBeVisibleAsync(Visible);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Remove photo" }).ClickAsync();
        await Assertions.Expect(Page.Locator("#userMenu .person-avatar")).ToHaveTextAsync("B" + stamp[..1].ToUpperInvariant(), new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        Assert.Equal(403, (await Page.APIRequest.PostAsync("/api/users/x/photo")).Status);

        // Two people now: Ana with her picture, Ben with his initials.
        await SignOutAsync();
        await Assertions.Expect(Page.Locator("#savedPeople .signin-person")).ToHaveCountAsync(2);
        await Assertions.Expect(Person(ben).Locator("img")).ToHaveCountAsync(0);
        await ShootAsync("saved-people");

        // Ben has no PIN: he's asked for his password, and the PIN icon says how to get one.
        await Person(ben).ClickAsync();
        await Assertions.Expect(Page.Locator("#password")).ToBeVisibleAsync(Visible);
        await Page.Locator("#usePin").ClickAsync();
        await Assertions.Expect(Page.Locator("#pinNote")).ToContainTextAsync("Account settings", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Page.Locator("#backToPeople").ClickAsync();

        // Ana: a wrong PIN, the switch to password and back, then the right PIN.
        await Person(ana).ClickAsync();
        await Assertions.Expect(Page.Locator("#savedPerson")).ToContainTextAsync(ana, new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await ShootAsync("pin");
        await EnterPinAsync("9999");
        await Assertions.Expect(Page.Locator(".auth-alert")).ToContainTextAsync("4 tries left", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Page.Locator("#usePassword").ClickAsync();
        await Assertions.Expect(Page.Locator("#password")).ToBeVisibleAsync(Visible);
        await ShootAsync("password");
        await Page.Locator("#usePin").ClickAsync();
        await EnterPinAsync(Pin);
        await WaitSignedInAsync();
        await WaitForInteractiveAsync();
        var me = (await (await Page.APIRequest.GetAsync("/api/account/me")).JsonAsync())!.Value;
        Assert.Equal(anaEmail, me.GetProperty("email").GetString());

        // Removing Ben from this device leaves Ana.
        await SignOutAsync();
        await Page.Locator("#managePeople").ClickAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = $"Remove {ben} from this device" }).ClickAsync();
        await Assertions.Expect(Page.Locator(".signin-person")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".signin-person")).ToContainTextAsync(ana);
    }

    [Fact]
    public async Task ForgottenPin_FiveWrongTriesNeedThePassword_ThenANewPinCanBeSet()
    {
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var email = $"cora-{stamp}@example.com";
        var name = $"Cora {stamp}";
        await LoginAsAdminAsync();
        var id = await AddStaffAsync(email, "Cora", stamp);
        await Context.ClearCookiesAsync();
        await LoginAsync(email, Password);
        await SetPinThroughSettingsAsync(Pin);
        await SignOutAsync();

        await Person(name).ClickAsync();
        for (var i = 0; i < 5; i++) await EnterPinAsync("9999");
        await Assertions.Expect(Page.Locator(".auth-alert")).ToContainTextAsync("Too many wrong PINs", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // The right PIN no longer helps either: only the password box is offered.
        await Page.GotoAsync(LoginPath);
        await Person(name).ClickAsync();
        await Assertions.Expect(Page.Locator("#pin")).ToHaveCountAsync(0);
        await Page.Locator("#password").FillAsync(Password);
        await Page.Locator("#savedSubmit").ClickAsync();
        await WaitSignedInAsync();

        // Signed in with the password, they set a new PIN, and that one works.
        await GotoAppAsync("account/settings");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Change PIN" }).ClickAsync();
        await FillFieldAsync(Exact("New PIN"), "7410");
        await FillFieldAsync(Exact("Confirm new PIN"), "7410");
        await FillFieldAsync(Exact("Your password"), Password);
        await Page.Locator("#savePin").ClickAsync();
        await WaitForToastAsync();
        await SignOutAsync();
        await Person(name).ClickAsync();
        await EnterPinAsync("7410");
        await WaitSignedInAsync();

        // An administrator resetting the password turns the PIN off, on every device.
        await SignOutAsync();
        var adminContext = await Fixture.Browser.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = BaseUrl });
        var admin = await adminContext.NewPageAsync();
        await admin.GotoAsync(LoginPath);
        await admin.FillAsync("#email", TestServerFixture.AdminEmail);
        await admin.FillAsync("#password", TestServerFixture.AdminPassword);
        await admin.ClickAsync("#loginSubmit");
        await admin.WaitForURLAsync(url => !url.Contains(LoginPath));
        var reset = await admin.APIRequest.PostAsync($"/api/users/{id}/password", new APIRequestContextOptions { DataObject = new { newPassword = "Other#Pass1", requirePasswordChange = false } });
        Assert.True(reset.Ok, await reset.TextAsync());
        // The audit trail tells a PIN sign-in from a password one, and never holds the PIN's hash.
        var audit = await (await admin.APIRequest.GetAsync("/api/audit-trail?pageSize=100")).TextAsync();
        Assert.Contains("with a PIN as " + email, audit);
        await adminContext.CloseAsync();
        await Page.GotoAsync(LoginPath);
        await Person(name).ClickAsync();
        await Assertions.Expect(Page.Locator("#password")).ToBeVisibleAsync(Visible);
        await Assertions.Expect(Page.Locator("#pin")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Pin_IsRefused_WithoutThisDevicesProof_AndAfterThePasswordChanged()
    {
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var email = $"dan-{stamp}@example.com";
        await LoginAsAdminAsync();
        await AddStaffAsync(email, "Dan", stamp);
        await Context.ClearCookiesAsync();
        await LoginAsync(email, Password);
        Assert.Equal(200, (await PostAsync("/api/account/pin", new { pin = Pin, currentPassword = Password })).Status);

        // The app: its password sign-in returns the proof, and the PIN works with that and nothing else.
        var login = await PostAsync("/api/auth/login", new { email, password = Password, saveUser = true });
        var saved = (await login.JsonAsync())!.Value.GetProperty("savedUser");
        Assert.True(saved.GetProperty("pinReady").GetBoolean());
        var token = saved.GetProperty("token").GetString()!;
        Assert.Equal(200, (await PostAsync("/api/auth/pin", new { token, pin = Pin })).Status);
        Assert.Equal(401, (await PostAsync("/api/auth/pin", new { token = "", pin = Pin })).Status);
        Assert.Equal(401, (await PostAsync("/api/auth/pin", new { token = token[..^4] + "AAAA", pin = Pin })).Status);
        Assert.Equal(401, (await PostAsync("/api/auth/pin", new { token, pin = "9999" })).Status);

        // Many guesses at once can't get past five.
        var guesses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => PostAsync("/api/auth/pin", new { token, pin = $"31{i:00}" })));
        Assert.All(guesses, g => Assert.NotEqual(200, g.Status));
        Assert.Equal(401, (await PostAsync("/api/auth/pin", new { token, pin = Pin })).Status);
        Assert.Equal(200, (await PostAsync("/api/auth/login", new { email, password = Password })).Status);
        Assert.Equal(200, (await PostAsync("/api/auth/pin", new { token, pin = Pin })).Status);

        // Changing the password: the old proof needs the new password first, this browser carries on.
        Assert.Equal(200, (await PostAsync("/api/account/change-password", new { currentPassword = Password, newPassword = "Newer#Pass1" })).Status);
        Assert.Equal(401, (await PostAsync("/api/auth/pin", new { token, pin = Pin })).Status);
        var people = (await (await PostAsync("/api/auth/saved-users", new { tokens = new[] { token, "nonsense" } })).JsonAsync())!.Value;
        Assert.Equal(1, people.GetArrayLength());
        Assert.False(people[0].GetProperty("pinReady").GetBoolean());
        await SignOutAsync();
        await Person($"Dan {stamp}").ClickAsync();
        await EnterPinAsync(Pin);
        await WaitSignedInAsync();
    }

    private Task<IAPIResponse> PostAsync(string url, object body) =>
        Page.APIRequest.PostAsync(url, new APIRequestContextOptions { DataObject = body });
}
