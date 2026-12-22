using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

public class BlazorPurchaseOrderTests : BlazorTestBase
{
    public BlazorPurchaseOrderTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    /// <summary>
    /// The whole pending-order lifecycle: create with a searched-for product, edit it (the classic
    /// Edit page never saved), approve — after which editing is locked — then "Receive" opens the
    /// shipment form with the order and its supplier already chosen.
    /// </summary>
    [Fact]
    public async Task PurchaseOrder_CreateEditApprove_ThenReceive()
    {
        await LoginAsAdminAsync();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var supplier = $"PO Supplier {stamp}";

        await GotoAppAsync("suppliers");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Add Supplier" }).ClickAsync();
        await FillFieldAsync("Supplier name", supplier);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.Locator(".mud-table-body")).ToContainTextAsync(supplier, new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        await CreateProductViaFormAsync($"PO Item A {stamp}", $"POA-{stamp}");
        await CreateProductViaFormAsync($"PO Item B {stamp}", $"POB-{stamp}");

        // Create
        await GotoAppAsync("purchase-orders/new");
        await SelectOptionAsync("Supplier", supplier);
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), $"POA-{stamp}", $"POA-{stamp}");
        await FillFieldAsync(Page.GetByLabel("Quantity").Nth(0), "10");
        await FillFieldAsync(Page.GetByLabel("Unit cost").Nth(0), "2.50");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create order" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });

        var content = Page.Locator("article.content");
        await Assertions.Expect(content).ToContainTextAsync("Pending approval");
        await Assertions.Expect(content).ToContainTextAsync($"PO Item A {stamp}");
        await Assertions.Expect(content).ToContainTextAsync("₱25.00");
        var orderNumber = (await Page.Locator("article.content h4").First.InnerTextAsync()).Trim();
        Assert.StartsWith("PO-", orderNumber);
        var detailsUrl = Page.Url;

        // Edit: add a second line
        await Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Edit", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+/edit$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator($"[data-product='POA-{stamp}']")).ToContainTextAsync($"PO Item A {stamp}", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), $"POB-{stamp}", $"POB-{stamp}");
        await FillFieldAsync(Page.GetByLabel("Quantity").First, "4");
        await FillFieldAsync(Page.GetByLabel("Unit cost").First, "1.25");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save changes" }).ClickAsync();
        await Page.WaitForURLAsync(detailsUrl, new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(content).ToContainTextAsync($"PO Item B {stamp}");
        await Assertions.Expect(content).ToContainTextAsync("₱30.00");

        // Approve — editing is then locked
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Approve" }).ClickAsync();
        await Assertions.Expect(content.Locator(".mud-chip").First).ToHaveTextAsync("Approved", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Edit", Exact = true })).ToHaveCountAsync(0);
        await Page.GotoAsync(detailsUrl + "/edit");
        await Assertions.Expect(Page.GetByText("can no longer be edited")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = BootTimeoutMs });

        // Receive: shipment form opens with this order (and so its supplier) selected
        await Page.GotoAsync(detailsUrl);
        await Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Receive shipment" }).ClickAsync(new LocatorClickOptions { Timeout = BootTimeoutMs });
        await Page.WaitForURLAsync(new Regex(@"/shipments\?poId=\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await FillFieldAsync("Tracking number", $"TRK-{stamp}");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save", Exact = true }).ClickAsync();
        var shipmentRow = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = $"TRK-{stamp}" });
        await Assertions.Expect(shipmentRow).ToContainTextAsync(supplier, new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(shipmentRow).ToContainTextAsync("14");   // both lines (10 + 4), as ordered

        // Everything ordered arrived, so the order is now Received and each line shows what came in.
        await Page.GotoAsync(detailsUrl);
        await Assertions.Expect(content.Locator(".mud-chip").First).ToHaveTextAsync("Received", new LocatorAssertionsToHaveTextOptions { Timeout = BootTimeoutMs });
        await Assertions.Expect(content).ToContainTextAsync("10");
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>An item that isn't in Products yet is created from the order form and lands on the order, for roles that may add products.</summary>
    [Fact]
    public async Task PurchaseOrder_CreateNewItem_IsAddedToTheOrder()
    {
        await LoginAsAdminAsync();
        var supplier = await CreateTestSupplierAsync();
        var stamp = Guid.NewGuid().ToString("N")[..8];

        await GotoAppAsync("purchase-orders/new");
        await Assertions.Expect(Page.GetByLabel("Expected delivery")).ToHaveCountAsync(0);
        await SelectOptionAsync("Supplier", supplier);
        var dialog = Page.Locator(".mud-dialog");
        var shots = Environment.GetEnvironmentVariable("E2E_SHOTS");

        async Task CreateItemAsync(string name, string sku, string cost)
        {
            await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create new item" }).ClickAsync();
            await FillFieldAsync(dialog.GetByLabel("Item name"), name);
            await FillFieldAsync(dialog.GetByLabel("SKU"), sku);
            await FillFieldAsync(dialog.GetByLabel("Cost price"), cost);
            await FillFieldAsync(dialog.GetByLabel("Markup %"), "50");
            if (!string.IsNullOrEmpty(shots))
            {
                await Page.SetViewportSizeAsync(390, 844);
                await Page.WaitForTimeoutAsync(500);
                await Page.ScreenshotAsync(new() { Path = Path.Combine(shots, "new-item-phone.png") });
            }
            await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Add to order" }).ClickAsync();
            await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        }

        await CreateItemAsync($"New Item A {stamp}", $"NIA-{stamp}", "12");
        var lineA = Page.Locator($"[data-product='NIA-{stamp}']");
        await Assertions.Expect(lineA).ToContainTextAsync($"New Item A {stamp}");
        await Assertions.Expect(lineA.GetByLabel("Unit cost")).ToHaveValueAsync("12.00");
        await CreateItemAsync($"New Item B {stamp}", $"NIB-{stamp}", "8");
        await Assertions.Expect(Page.Locator($"[data-product='NIB-{stamp}']")).ToContainTextAsync($"New Item B {stamp}");
        // Picking an item that's already there adds one more of it, not a second line.
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), $"NIB-{stamp}", $"NIB-{stamp}");
        await Assertions.Expect(Page.Locator(".po-line")).ToHaveCountAsync(2);
        await Assertions.Expect(Page.Locator($"[data-product='NIB-{stamp}']").GetByLabel("Quantity")).ToHaveValueAsync("2");
        if (!string.IsNullOrEmpty(shots))
        {
            await Page.WaitForTimeoutAsync(500);
            await Page.ScreenshotAsync(new() { Path = Path.Combine(shots, "order-phone.png") });
            await Page.SetViewportSizeAsync(1280, 800);
            await Page.WaitForTimeoutAsync(500);
            await Page.ScreenshotAsync(new() { Path = Path.Combine(shots, "order-desktop.png") });
        }

        await FillFieldAsync(lineA.GetByLabel("Quantity"), "10");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create order" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        var content = Page.Locator("article.content");
        await Assertions.Expect(content).ToContainTextAsync($"New Item A {stamp}", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(content).ToContainTextAsync("₱136.00");
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// A role that may only create orders: no "Create new item", but it can save a draft, come back to it, add to it
    /// and finish it; a draft can't be approved or received, and a finished order can't be edited by that role.
    /// </summary>
    [Fact]
    public async Task PurchaseOrder_Draft_SavedContinuedAndFinishedByItsCreator()
    {
        const string password = "Staff#Pass12";
        var stamp = Guid.NewGuid().ToString("N")[..8];
        await LoginAsAdminAsync();
        var supplier = await CreateTestSupplierAsync();
        var product = await CreateTestProductAsync();
        var role = await Page.APIRequest.PostAsync("/api/roles", new APIRequestContextOptions
        {
            DataObject = new { name = $"E2E Buyer {stamp}", pages = new[] { "Purchase Order List", "Purchase Order Create" } }
        });
        Assert.True(role.Ok, await role.TextAsync());
        var roleId = (await role.JsonAsync())!.Value.GetProperty("id").GetString();
        var email = $"buyer-{stamp}@example.com";
        var user = await Page.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
        {
            DataObject = new { email, firstName = "Buyer", lastName = "Tester", password, roleIds = new[] { roleId }, requirePasswordChange = false }
        });
        Assert.True(user.Ok, await user.TextAsync());

        await Context.ClearCookiesAsync();
        await LoginAsync(email, password);
        await GotoAppAsync("purchase-orders/new");
        await Assertions.Expect(Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create order" })).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create new item" })).ToHaveCountAsync(0);

        // A supplier is all a draft needs.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save draft" }).ClickAsync();
        await Assertions.Expect(Page.GetByText("Choose a supplier to save the draft")).ToBeVisibleAsync();
        await SelectOptionAsync("Supplier", supplier);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save draft" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        var chip = Page.Locator("article.content .mud-chip").First;
        await Assertions.Expect(chip).ToHaveTextAsync("Draft", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });
        var id = Page.Url.Split('/').Last();

        // Continue: an order still needs an item before it can be created.
        await Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Continue order" }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create order" }).ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByText("add at least one item")).ToBeVisibleAsync();
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), product, product);
        await FillFieldAsync(Page.GetByLabel("Quantity").First, "3");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create order" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/purchase-orders/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(chip).ToHaveTextAsync("Pending approval", new LocatorAssertionsToHaveTextOptions { Timeout = UiTimeoutMs });

        // Finished: no longer this role's to change.
        await Assertions.Expect(Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Edit", Exact = true })).ToHaveCountAsync(0);
        Assert.Equal(403, (await Page.APIRequest.DeleteAsync($"/api/purchase-orders/{id}")).Status);
        await AssertNoBlazorErrorAsync();
    }

    // Something a customer asked for that nobody knows yet: only its name is needed.
    [Fact]
    public async Task PurchaseOrder_CreateNewItem_WithoutAnSku_GetsATemporaryOne()
    {
        await LoginAsAdminAsync();
        var name = $"Unknown Item {Guid.NewGuid().ToString("N")[..8]}";
        await GotoAppAsync("purchase-orders/new");
        var dialog = Page.Locator(".mud-dialog");
        var add = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Add to order" });

        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create new item" }).ClickAsync();
        await add.ClickAsync();
        await Assertions.Expect(dialog).ToContainTextAsync("Enter the item's name.");
        await FillFieldAsync(dialog.GetByLabel("Item name"), name);
        await ShootAsync(Page, "new-item-no-sku.png");
        await add.ClickAsync();
        await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        var line = Page.Locator(".po-line", new PageLocatorOptions { HasTextString = name });
        await Assertions.Expect(line).ToContainTextAsync("TEMP-");

        // The name is all there is to tell it by, so the same one isn't added twice.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create new item" }).ClickAsync();
        await FillFieldAsync(dialog.GetByLabel("Item name"), name.ToUpperInvariant());
        await add.ClickAsync();
        await Assertions.Expect(dialog).ToContainTextAsync("is already in your products", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
    }

    // A role that orders but can't add products sees only the name, and the server allows it nothing more.
    [Fact]
    public async Task PurchaseOrder_StaffWithThePermission_AddANewItemByNameOnly()
    {
        await LoginAsAdminAsync();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        const string password = "Order-Staff-1!";

        async Task<IPage> SignInAsync(string who, params string[] pages)
        {
            var role = await Context.APIRequest.PostAsync("/api/roles", new APIRequestContextOptions { DataObject = new { name = $"E2E {who} {stamp}", pages } });
            Assert.True(role.Ok, await role.TextAsync());
            var roleId = (await role.JsonAsync())!.Value.GetProperty("id").GetString();
            var email = $"{who}-{stamp}@e2e.test";
            var user = await Context.APIRequest.PostAsync("/api/users", new APIRequestContextOptions
            {
                DataObject = new { email, firstName = "Olga", lastName = "Orders", password, roleIds = new[] { roleId }, requirePasswordChange = false }
            });
            Assert.True(user.Ok, await user.TextAsync());
            var context = await Fixture.Browser.Browser.NewContextAsync(new BrowserNewContextOptions
            {
                BaseURL = BaseUrl, IgnoreHTTPSErrors = true, ViewportSize = new ViewportSize { Width = 390, Height = 844 }, DeviceScaleFactor = 2, IsMobile = true, HasTouch = true
            });
            var page = await context.NewPageAsync();
            await page.GotoAsync(LoginPath);
            await page.FillAsync("#email", email);
            await page.FillAsync("#password", password);
            await page.ClickAsync("#loginSubmit");
            await page.WaitForURLAsync(url => !url.Contains(LoginPath), new PageWaitForURLOptions { Timeout = 30000 });
            await page.GotoAsync("purchase-orders/new");
            await page.Locator(".page[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions { Timeout = BootTimeoutMs });
            await Assertions.Expect(page.GetByLabel("Add an item")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
            return page;
        }

        var page = await SignInAsync("orders", "Purchase Order List", "Purchase Order Create", "Purchase Order Add New Item");
        var name = $"Asked For {stamp}";
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create new item" }).ClickAsync();
        var dialog = page.Locator(".mud-dialog");
        await FillFieldAsync(dialog.GetByLabel("Item name"), name);
        await Assertions.Expect(dialog.Locator("input")).ToHaveCountAsync(1);
        await ShootAsync(page, "new-item-staff.png");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Add to order" }).ClickAsync();
        await Assertions.Expect(page.Locator(".po-line", new PageLocatorOptions { HasTextString = name })).ToContainTextAsync("TEMP-",
            new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        var product = await page.APIRequest.PostAsync("/api/products", new APIRequestContextOptions { DataObject = new { name = $"Full {stamp}", productCode = $"F-{stamp}" } });
        Assert.Equal(403, product.Status);
        await page.Context.CloseAsync();

        page = await SignInAsync("plain", "Purchase Order List", "Purchase Order Create");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create new item" })).ToHaveCountAsync(0);
        var refused = await page.APIRequest.PostAsync("/api/purchase-orders/new-item", new APIRequestContextOptions { DataObject = new { name = $"Refused {stamp}" } });
        Assert.Equal(403, refused.Status);
        await page.Context.CloseAsync();
    }

    private static async Task ShootAsync(IPage page, string file)
    {
        if (Environment.GetEnvironmentVariable("E2E_SHOTS") is not { Length: > 0 } shots) return;
        await page.SetViewportSizeAsync(390, 844);
        await page.WaitForTimeoutAsync(500);
        await page.ScreenshotAsync(new() { Path = Path.Combine(shots, file) });
    }

    /// <summary>Dashboard "Quick order": the first item starts a draft, the next goes on it; drafts can't be approved and can be discarded.</summary>
    [Fact]
    public async Task QuickOrderWidget_StartsADraft_ThenAddsToIt()
    {
        await LoginAsAdminAsync();
        var supplier = await CreateTestSupplierAsync();
        var first = await CreateTestProductAsync();
        var second = await CreateTestProductAsync();
        var shots = Environment.GetEnvironmentVariable("E2E_SHOTS");

        await GotoAppAsync("");
        var widget = Page.Locator("[data-widget='QuickOrderWidget']");
        var dialog = Page.Locator(".mud-dialog");
        async Task AddAsync(string product, string quantity, bool newDraft)
        {
            await widget.GetByTestId("quick-order-add").ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs });
            await PickAutocompleteAsync(dialog.GetByLabel("Item"), product, product);
            await FillFieldAsync(dialog.GetByLabel("Quantity"), quantity);
            if (newDraft)
            {
                // Other tests may have left drafts, in which case the newest one is already chosen.
                if (await dialog.GetByLabel("Supplier").CountAsync() == 0) await SelectOptionAsync("Purchase order", "New draft");
                await SelectOptionAsync("Supplier", supplier);
            }
            if (!string.IsNullOrEmpty(shots))
            {
                await Page.SetViewportSizeAsync(390, 844);
                await Page.WaitForTimeoutAsync(500);
                await Page.ScreenshotAsync(new() { Path = Path.Combine(shots, newDraft ? "quick-order-new.png" : "quick-order-add.png") });
            }
            await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Add to draft" }).ClickAsync();
            await Assertions.Expect(dialog).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        }

        await AddAsync(first, "5", newDraft: true);
        var row = widget.Locator("li", new LocatorLocatorOptions { HasTextString = supplier });
        await Assertions.Expect(row).ToContainTextAsync("1 item", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await AddAsync(second, "2", newDraft: false);
        await Assertions.Expect(row).ToContainTextAsync("2 items", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await AddAsync(first, "4", newDraft: false); // already on it: 5 + 4
        await Assertions.Expect(row).ToContainTextAsync("2 items");
        if (!string.IsNullOrEmpty(shots)) await widget.ScreenshotAsync(new() { Path = Path.Combine(shots, "quick-order-widget.png") });

        await row.Locator("a").ClickAsync();
        var line = Page.Locator(".po-line", new PageLocatorOptions { HasTextString = first });
        await Assertions.Expect(line.GetByLabel("Quantity")).ToHaveValueAsync("9", new LocatorAssertionsToHaveValueOptions { Timeout = UiTimeoutMs });

        var id = new Regex(@"/purchase-orders/(\d+)/edit").Match(Page.Url).Groups[1].Value;
        Assert.Equal(400, (await Page.APIRequest.PostAsync($"/api/purchase-orders/{id}/approve")).Status);
        await GotoAppAsync($"purchase-orders/{id}");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Discard draft" }).ClickAsync(new LocatorClickOptions { Timeout = UiTimeoutMs });
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Discard", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync("**/purchase-orders", new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        Assert.Equal(404, (await Page.APIRequest.GetAsync($"/api/purchase-orders/{id}")).Status);
        await AssertNoBlazorErrorAsync();
    }
}
