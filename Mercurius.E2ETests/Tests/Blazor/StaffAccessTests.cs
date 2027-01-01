using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>What people see with a small role, and managing them: roles, deactivating, their own account, locking out.</summary>
public class StaffAccessTests : BlazorTestBase
{
    public StaffAccessTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private async Task SwitchToAsync(string email, string password = StaffPassword)
    {
        await Context.ClearCookiesAsync();
        await LoginAsync(email, password);
    }

    /// <summary>
    /// A cashier who can only sell and look at products and invoices: the menu and Settings offer nothing
    /// else, every other page says no access, and the server refuses their data and changes too.
    /// </summary>
    [Fact]
    public async Task Cashier_SeesOnlyTheirPages_AndTheServerRefusesTheRest()
    {
        await LoginAsAdminAsync();
        var category = $"Till Category {Stamp()}";
        await ApiPostAsync("/api/product-categories", new { name = category });
        await SwitchToAsync(await ApiCreateStaffAsync("Cashier", "Create New Sale", "Product List Page", "Invoice List", "Invoice View"));

        await GotoAppAsync("sell");
        // The category filter needs nothing beyond selling.
        await ExpectVisibleAsync(Page.Locator(".category-chips").GetByText(category));
        var menu = Page.Locator(".sidebar-nav");
        foreach (var hidden in new[] { "dashboard", "customers", "wholesale", "purchase-orders", "shipments", "adjustments", "stock-approvals", "stock-count", "gcash", "reports" })
        {
            await ExpectCountAsync(menu.Locator($"a[href='{hidden}']"), 0);
        }

        await GotoInAppAsync("settings");
        await ExpectVisibleAsync(Page.Locator(".settings-card").First);
        Assert.Equal(new[] { "My account", "Install app" }, await Page.Locator(".settings-card .mud-typography-h6").AllInnerTextsAsync());

        foreach (var page in new[]
                 {
                     "customers", "gcash", "gcash/deposits", "products/new", "products/import", "purchase-orders", "purchase-orders/new", "shipments", "shipments/1", "adjustments",
                     "stock-approvals", "stock-count", "wholesale", "wholesale/new", "reports/top-items", "reports/item-sales", "reports/supplier-prices", "product-categories",
                     "category-fields", "locations", "suppliers", "adjustment-reasons", "refund-reasons", "discounts", "tax", "users-admin", "roles-manager",
                     "audit-trail", "loyverse-sync", "receipt-reader", "receipt-names", "claude-connection", "appearance", "database-backups", "logs", "platform-admin"
                 })
        {
            await GotoInAppAsync(page);
            await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync(new Regex("have access"),
                new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
            await AssertNoBlazorErrorAsync();
        }

        foreach (var url in new[]
                 {
                     "customers", "purchase-orders", "shipments", "shipments/1", "adjustments", "stock-changes", "wholesale", "users", "roles", "audit-trail", "suppliers", "platform/tenants",
                     "admin/api-keys", "admin/loyverse/settings", "admin/tax", "logs", "admin/backups", "dashboard", "reports/supplier-prices"
                 })
        {
            Assert.Equal(403, (await Page.APIRequest.GetAsync($"/api/{url}")).Status);
        }
        Assert.Equal(403, (await Page.APIRequest.PostAsync("/api/products", new() { DataObject = new { name = "Nope", productCode = "NOPE" } })).Status);
        Assert.Equal(403, (await Page.APIRequest.PostAsync("/api/invoice-list/refund", new() { DataObject = new { invoiceItemId = 1, quantity = 1, refundReasonId = 1 } })).Status);
    }

    [Fact]
    public async Task User_RolesChanged_Deactivated_ThenActivatedAgain()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var email = await ApiCreateStaffAsync("Robin", "Create New Sale");
        await GotoAppAsync("users-admin");
        var row = Row(email);

        // Another role on top.
        await ButtonIn(row, "Roles").ClickAsync();
        await Dialog.GetByLabel("Manager", new LocatorGetByLabelOptions { Exact = true }).ClickAsync();
        await ButtonIn(Dialog, "Save").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(row, "Manager");

        // Asked first; then gone from the list unless deactivated people are shown.
        await ButtonIn(row, "Deactivate").ClickAsync();
        await ExpectTextAsync(Dialog, "won't be able to sign in");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectCountAsync(row, 1);
        await ButtonIn(row, "Deactivate").ClickAsync();
        await ButtonIn(Dialog, "Deactivate").ClickAsync();
        await ExpectCountAsync(row, 0);
        await Page.GetByLabel("Show deactivated users").ClickAsync();
        await ExpectVisibleAsync(ButtonIn(row, "Activate"));

        await using (var other = await Fixture.Browser.Browser.NewContextAsync(new() { BaseURL = BaseUrl }))
        {
            var page = await other.NewPageAsync();
            async Task TryAsync()
            {
                await page.GotoAsync(LoginPath + "?view=form");
                await page.FillAsync("#email", email);
                await page.FillAsync("#password", StaffPassword);
                await page.ClickAsync("#loginSubmit");
            }
            await TryAsync();
            await ExpectTextAsync(page.Locator(".auth-alert"), "deactivated");

            await ButtonIn(row, "Activate").ClickAsync();
            await ExpectVisibleAsync(ButtonIn(row, "Deactivate"));
            await TryAsync();
            await page.WaitForURLAsync(url => !url.Contains(LoginPath), new() { Timeout = 30000 });
        }

        // Nobody can deactivate themselves.
        await ExpectCountAsync(ButtonIn(Page.Locator(".mud-table-body tr.mud-table-row").Filter(new() { HasNotText = email }), "Deactivate"), 0);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task AccountSettings_ChangeDetailsAndPassword()
    {
        const string newPassword = "Fresh#Pass34";
        await LoginAsAdminAsync();
        var email = await ApiCreateStaffAsync("Sam", "Create New Sale");
        await SwitchToAsync(email);
        await GotoAppAsync("account/settings");
        await ExpectVisibleAsync(Page.GetByText($"Signed in as {email}"));

        await FillFieldAsync("First name", "Samantha");
        await FillFieldAsync("Phone number", "0917 555 0101");
        await Button("Save details").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Your details were saved."));

        async Task ChangeAsync(string current, string next, string confirm)
        {
            await FillFieldAsync(Page.GetByLabel("Current password", new() { Exact = true }).First, current);
            await FillFieldAsync(Page.GetByLabel("New password", new() { Exact = true }), next);
            await FillFieldAsync(Page.GetByLabel("Confirm new password", new() { Exact = true }), confirm);
            await Button("Change password").ClickAsync();
        }
        var error = Page.Locator("article.content .mud-alert");
        await Button("Change password").ClickAsync();
        await ExpectTextAsync(error, "Enter your current password and a new one.");
        await ChangeAsync(StaffPassword, newPassword, "Different#1");
        await ExpectTextAsync(error, "The new passwords don't match.");
        await ChangeAsync("Not#MyPass1", newPassword, newPassword);
        await Assertions.Expect(error).ToContainTextAsync(new Regex("password", RegexOptions.IgnoreCase));
        await Assertions.Expect(error).Not.ToContainTextAsync("don't match", new() { Timeout = UiTimeoutMs });
        await ChangeAsync(StaffPassword, newPassword, newPassword);
        await ExpectVisibleAsync(Page.GetByText("Your password was changed."));

        // Still signed in here, and the new details and password are kept.
        await GotoAppAsync("account/settings");
        await Assertions.Expect(Field("First name")).ToHaveValueAsync("Samantha", new() { Timeout = UiTimeoutMs });
        await Assertions.Expect(Field("Phone number")).ToHaveValueAsync("0917 555 0101");
        await SwitchToAsync(email, newPassword);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task FiveWrongPasswords_LockTheAccount()
    {
        await LoginAsAdminAsync();
        var email = await ApiCreateStaffAsync("Lou", "Create New Sale");
        await Context.ClearCookiesAsync();
        for (var i = 0; i < 5; i++)
        {
            await Page.GotoAsync(LoginPath + "?view=form");
            await Page.FillAsync("#email", email);
            await Page.FillAsync("#password", "Wrong#Pass" + i);
            await Page.ClickAsync("#loginSubmit");
            if (i < 4) await ExpectTextAsync(Page.Locator(".auth-alert"), "don't match");
        }
        await ExpectVisibleAsync(Page.GetByText("Account locked").First);

        // The right password doesn't open it either.
        await Page.GotoAsync(LoginPath + "?view=form");
        await Page.FillAsync("#email", email);
        await Page.FillAsync("#password", StaffPassword);
        await Page.ClickAsync("#loginSubmit");
        await ExpectVisibleAsync(Page.GetByText("locked for 15 minutes"));
        await Page.GetByText("Back to sign in").ClickAsync();
        await Page.WaitForURLAsync(url => url.Contains(LoginPath));
    }

    /// <summary>Bookmarks from the old site still open the page they meant.</summary>
    [Fact]
    public async Task OldAddresses_OpenTheCurrentPages()
    {
        await LoginAsAdminAsync();
        foreach (var (old, now) in new[]
                 {
                     ("/app/products", "/products"), ("/Home/Index", "/"), ("/Products/Create", "/products/new"), ("/Products/Details/5", "/products/5"),
                     ("/Products/Edit/5", "/products/5"), ("/Invoices/Details/7", "/invoices/7"), ("/Sales/NewSale", "/sell"), ("/Customers/Create", "/customers"),
                     ("/Suppliers/Edit/3", "/suppliers"), ("/PurchaseOrders", "/purchase-orders"), ("/PurchaseOrders/Edit/4", "/purchase-orders/4/edit"),
                     ("/Shipment/Create", "/shipments"), ("/AdjustmentReasons/Index", "/adjustment-reasons"), ("/RolesManager", "/roles-manager"),
                     ("/MedicineBatches?productId=5", "/medicine-batches/5"), ("/Identity/Account/Manage", "/account/settings"), ("/data-query", "/settings")
                 })
        {
            var response = await Page.APIRequest.GetAsync(old, new() { MaxRedirects = 0 });
            Assert.True(response.Status == 301, $"{old} answered {response.Status}");
            Assert.Equal(now, response.Headers["location"]);
        }
        await Page.GotoAsync("/account/access-denied");
        await ExpectVisibleAsync(Page.Locator("#accessDeniedMessage"));
    }
}
