using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Notifications on an approver's phone. <see cref="FakePushService"/> stands in for Apple's and Google's, which deliver the real ones.</summary>
public class NotificationTests : BlazorTestBase
{
    public NotificationTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator BellPanel => Page.Locator("#bellPanel");

    [Fact]
    public async Task StockChanges_ReachTheApproversPhone_UntilItIsTurnedOff()
    {
        var push = Fixture.Server.FakePush;
        var phone = "phone-" + Stamp();
        await push.GivePhoneAsync(Context, phone);
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Paracetamol", price: 10, stock: 20);
        var ghen = await ApiCreateStaffAsync("Ghen", "Dashboard", "Adjustments Request");
        using var ghensDevice = await SignInElsewhereAsync(ghen);

        // Turned on from the bell, with a test.
        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync("");
        await Page.Locator("#bell").ClickAsync();
        await ExpectTextAsync(BellPanel, "Nothing is waiting for you.");
        await BellPanel.GetByText("Notifications on this device").ClickAsync();
        await Page.Locator("#turnOnNotifications").ClickAsync();
        await ExpectVisibleAsync(Page.GetByTestId("notifications-on"));
        await Page.Locator("#testNotification").ClickAsync();
        await PhoneShowsAsync(phone, "Notifications work");

        await AskAsync(ghensDevice, product, -3);
        var alert = await PhoneShowsAsync(phone, "Stock change to approve");
        Assert.Contains("Paracetamol, 20 to 17", alert.Text);
        Assert.StartsWith("Ghen ", alert.Text);
        Assert.Equal(BaseUrl + "/stock-approvals", alert.Opens);
        // Those that follow at once come together, and each alert says all that waits.
        await AskAsync(ghensDevice, product, 5);
        await AskAsync(ghensDevice, product, 1);
        await PhoneShowsAsync(phone, "3 stock changes to approve");

        // Mercurius was taken off the phone: the server stops sending there, and says so when it is asked to.
        push.Remove(phone);
        await Page.Locator("#testNotification").ClickAsync();
        await ExpectTextAsync(Page.Locator("#notificationsError"), "This device no longer accepts notifications. Turn them off and on again.");
        await Page.Locator("#testNotification").ClickAsync();
        await ExpectTextAsync(Page.Locator("#notificationsError"), "Notifications are off on this device.");
        await Page.Locator("#turnOffNotifications").ClickAsync();
        await ExpectVisibleAsync(Page.Locator("#turnOnNotifications"));
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>A phone that someone else signs in on doesn't show them the owner's alerts, and staff can't turn them on.</summary>
    [Fact]
    public async Task SomeoneElseOnTheSamePhone_DoesNotGetTheOwnersAlerts()
    {
        var push = Fixture.Server.FakePush;
        var phone = "phone-" + Stamp();
        await push.GivePhoneAsync(Context, phone);
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var ghen = await ApiCreateStaffAsync("Ghen", "Dashboard", "Adjustments Request");
        await GotoAppAsync("account/settings");
        await Page.Locator("#turnOnNotifications").ClickAsync();
        await ExpectVisibleAsync(Page.GetByTestId("notifications-on"));
        Assert.True(await Page.EvaluateAsync<bool>("() => localStorage.getItem('fake-push') !== null"));

        await Context.ClearCookiesAsync();
        await LoginAsync(ghen, StaffPassword);
        await GotoAppAsync("account/settings");
        await WaitUntilAsync("async () => localStorage.getItem('fake-push') === null");
        await ExpectVisibleAsync(Page.Locator("article.content h4").First);
        await ExpectCountAsync(Page.Locator("#notifications"), 0);
        Assert.Equal(403, (await Page.APIRequest.GetAsync("/api/notifications/key")).Status);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>The phone's side: Mercurius's service worker shows what arrives, one at a time, and a tap opens the page it is about.</summary>
    [Fact]
    public async Task ANotification_IsShown_AndATapOpensItsPage()
    {
        await LoginAsAdminAsync();
        var owner = await SignInToNewBusinessAsync();

        // The browser the other tests use shows no notifications; the full Chromium does.
        await using var browser = await Fixture.Browser.Playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var context = await browser.NewContextAsync(new() { BaseURL = BaseUrl, Permissions = ["notifications"] });
        var page = await context.NewPageAsync();
        await page.GotoAsync(LoginPath);
        await page.FillAsync("#email", owner);
        await page.FillAsync("#password", StaffPassword);
        await page.ClickAsync("#loginSubmit");
        await page.Locator(".page[data-interactive='true']").WaitForAsync(new() { Timeout = BootTimeoutMs });

        var devTools = await context.NewCDPSessionAsync(page);
        var worker = new TaskCompletionSource<string>();
        devTools.Event("ServiceWorker.workerRegistrationUpdated").OnEvent += (_, update) =>
        {
            foreach (var registration in update!.Value.GetProperty("registrations").EnumerateArray()) worker.TrySetResult(registration.GetProperty("registrationId").GetString()!);
        };
        await page.EvaluateAsync("() => navigator.serviceWorker.ready.then(() => true)");
        await devTools.SendAsync("ServiceWorker.enable");
        var registrationId = await worker.Task.WaitAsync(TimeSpan.FromSeconds(15));

        async Task ArrivesAsync(string title, string text)
        {
            var message = JsonSerializer.Serialize(new { web_push = 8030, notification = new { title, body = text, navigate = BaseUrl + "/stock-approvals", lang = "en" } });
            await devTools.SendAsync("ServiceWorker.deliverPushMessage", new Dictionary<string, object> { ["origin"] = BaseUrl, ["registrationId"] = registrationId, ["data"] = message });
            var shown = "";
            for (var i = 0; i < 50 && shown != $"{title}: {text}"; i++)
            {
                await Task.Delay(200);
                shown = await page.EvaluateAsync<string>("async () => (await (await navigator.serviceWorker.ready).getNotifications()).map(n => n.title + ': ' + n.body).join(' | ')");
            }
            Assert.Equal($"{title}: {text}", shown);
        }
        await ArrivesAsync("Stock change to approve", "Ghen");
        await ArrivesAsync("2 stock changes to approve", "Ghen and Airin"); // instead of the first

        // A tap. Playwright can't tap a notification, so the worker is told that one was.
        var tools = await browser.NewBrowserCDPSessionAsync();
        var targets = (await tools.SendAsync("Target.getTargets"))!.Value.GetProperty("targetInfos").EnumerateArray();
        var attached = await tools.SendAsync("Target.attachToTarget", new Dictionary<string, object>
        {
            ["targetId"] = targets.Single(t => t.GetProperty("type").GetString() == "service_worker").GetProperty("targetId").GetString()!, ["flatten"] = false
        });
        await tools.SendAsync("Target.sendMessageToTarget", new Dictionary<string, object>
        {
            ["sessionId"] = attached!.Value.GetProperty("sessionId").GetString()!,
            ["message"] = JsonSerializer.Serialize(new { id = 1, method = "Runtime.evaluate", @params = new { expression = """
                WindowClient.prototype.focus = async function () { return this; }; // only allowed after a real tap
                self.registration.getNotifications().then(([notification]) => self.dispatchEvent(new NotificationEvent('notificationclick', { notification })));
                """ } })
        });
        await Assertions.Expect(page).ToHaveURLAsync(BaseUrl + "/stock-approvals", new() { Timeout = UiTimeoutMs });
        Assert.Equal(0, await page.EvaluateAsync<int>("async () => (await (await navigator.serviceWorker.ready).getNotifications()).length"));
    }

    private async Task<HttpClient> SignInElsewhereAsync(string email)
    {
        var device = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        var answer = await device.PostAsJsonAsync("/api/auth/login", new { email, password = StaffPassword });
        device.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString());
        return device;
    }

    private static async Task AskAsync(HttpClient device, int product, decimal difference)
    {
        var answer = await device.PostAsJsonAsync("/api/stock-changes", new { productId = product, difference, stockSeen = 20, reasonId = 0, note = "Recount" });
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
    }

    private async Task<FakePushService.Notification> PhoneShowsAsync(string phone, string title)
    {
        for (var i = 0; i < 75; i++)
        {
            if (Fixture.Server.FakePush.ReceivedOn(phone).FirstOrDefault(n => n.Title == title) is { } shown) return shown;
            await Task.Delay(200);
        }
        throw new TimeoutException($"No \"{title}\" within 15 seconds; the phone got: {string.Join(", ", Fixture.Server.FakePush.ReceivedOn(phone).Select(n => n.Title))}");
    }
}
