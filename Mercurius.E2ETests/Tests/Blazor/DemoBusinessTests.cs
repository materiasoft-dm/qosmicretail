using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// Platform Admin → "Demo business" (DemoBusinessApiController / DemoTenantSeeder): a new business
/// filled with sample pharmacy data, for sales demos. It must land entirely in the new business
/// (the admin's own business keeps exactly what it had), its staff must be able to sign in, and
/// the numbers must hang together (sales, stock, refunds).
/// </summary>
public class DemoBusinessTests : BlazorTestBase
{
    public DemoBusinessTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private const string DemoPassword = "Demo@12345";

    private async Task<IBrowserContext> SignedInContextAsync(string email, string password)
    {
        var context = await Fixture.Browser.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = BaseUrl, IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        await page.GotoAsync(LoginPath);
        await page.FillAsync("#email", email);
        await page.FillAsync("#password", password);
        await page.ClickAsync("#loginSubmit");
        await page.WaitForURLAsync(url => !url.Contains(LoginPath), new PageWaitForURLOptions { Timeout = 30000 });
        return context;
    }

    private static async Task<JsonElement> GetJsonAsync(IBrowserContext ctx, string url)
    {
        var response = await ctx.APIRequest.GetAsync(url);
        Assert.True(response.Ok, $"{url} answered {response.Status}: {await response.TextAsync()}");
        return JsonDocument.Parse(await response.TextAsync()).RootElement.Clone();
    }

    [Fact]
    public async Task CreateDemoBusiness_FillsOnlyTheNewBusiness_AndItsStaffCanSignIn()
    {
        var stamp = DateTime.UtcNow.ToString("HHmmssfff");
        var name = $"Monkey Business {stamp}";
        var domain = $"mb{stamp}.example.com";

        var admin = await SignedInContextAsync(TestServerFixture.AdminEmail, TestServerFixture.AdminPassword);
        var ownProductsBefore = (await GetJsonAsync(admin, "/api/products?pageSize=1")).GetProperty("total").GetInt32();

        // Through the page, like DM will.
        var page = await admin.NewPageAsync();
        await page.GotoAsync("/platform-admin");
        await page.WaitForSelectorAsync(".page[data-interactive='true']");
        await page.ClickAsync("#demoBusinessButton");
        await page.FillAsync("#demoName", name);
        await page.FillAsync("#demoEmail", $"owner@{domain}");
        await page.FillAsync("#demoPassword", DemoPassword);
        await page.FillAsync("#demoDays", "21");
        await page.Keyboard.PressAsync("Tab");
        await page.ClickAsync("#demoCreate");
        await page.WaitForSelectorAsync("#demoDone", new PageWaitForSelectorOptions { Timeout = 180000 });

        var status = await GetJsonAsync(admin, "/api/platform/demo-business");
        Assert.Equal("Done", status.GetProperty("state").GetString());
        Assert.True(status.GetProperty("products").GetInt32() >= 300);
        Assert.True(status.GetProperty("sales").GetInt32() > 300);
        Assert.Equal(7, status.GetProperty("staffAccounts").GetArrayLength());

        // Nothing landed in the platform admin's own business.
        Assert.Equal(ownProductsBefore, (await GetJsonAsync(admin, "/api/products?pageSize=1")).GetProperty("total").GetInt32());

        // The owner sees the demo data; a cashier signs in with the same password.
        var owner = await SignedInContextAsync($"owner@{domain}", DemoPassword);
        for (var pageNo = 1; pageNo <= 2; pageNo++)
        {
            var products = await GetJsonAsync(owner, $"/api/products?pageSize=200&page={pageNo}");
            Assert.True(products.GetProperty("total").GetInt32() >= 300);
            foreach (var product in products.GetProperty("items").EnumerateArray())
            {
                Assert.True(product.GetProperty("stock").GetDecimal() >= 0, $"{product.GetProperty("name")} has negative stock");
            }
        }
        var invoices = await GetJsonAsync(owner, $"/api/invoice-list?pageSize=5&from={DateTime.UtcNow.AddDays(-30):yyyy-MM-dd}&to={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}");
        Assert.True(invoices.GetProperty("total").GetInt32() > 100);

        var cashier = await SignedInContextAsync($"jericho.manalo@{domain}", DemoPassword);
        await GetJsonAsync(cashier, "/api/account/me");

        // A second business with the same name is refused.
        var again = await admin.APIRequest.PostAsync("/api/platform/demo-business", new APIRequestContextOptions
        {
            DataObject = new { businessName = name, adminEmail = $"other@{domain}", password = DemoPassword, days = 14 }
        });
        Assert.Equal(400, again.Status);

        await owner.CloseAsync();
        await cashier.CloseAsync();
        await admin.CloseAsync();
    }
}
