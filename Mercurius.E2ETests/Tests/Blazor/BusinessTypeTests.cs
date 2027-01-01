using System.Text.Json;
using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// The business type chosen when a tenant is created (BusinessTypes): its starter categories, fields and refund reasons,
/// the batch and expiry switch, and wording that isn't a pharmacy's.
/// </summary>
public class BusinessTypeTests : BlazorTestBase
{
    private const string Password = "Tenant@12345";
    private static readonly Regex PharmacyWords = new("pharmac|medicin|dosage|tablet|capsule|prescription|batch|expir", RegexOptions.IgnoreCase);

    public BusinessTypeTests(MercuriusCollectionFixture fixture) : base(fixture) { }


    private static async Task<JsonElement> JsonOf(IAPIResponse response)
    {
        Assert.True(response.Ok, $"{response.Url} answered {response.Status}: {await response.TextAsync()}");
        return (await response.JsonAsync())!.Value;
    }

    private async Task<JsonElement> GetAsync(string url) => await JsonOf(await Page.APIRequest.GetAsync(url));
    private async Task<JsonElement> PostAsync(string url, object body) => await JsonOf(await Page.APIRequest.PostAsync(url, new() { DataObject = body }));

    // Signed in as the platform admin before, as the new business's admin after.
    private async Task<int> CreateAndSignInAsync(string businessType, bool? tracksExpiry = null)
    {
        var stamp = Stamp();
        var email = $"bt-{stamp}@example.com";
        var tenant = await PostAsync("/api/platform/tenants", new
        {
            tenantName = $"Type {businessType} {stamp}", businessType, tracksExpiry, firstLocationName = "Main", adminEmail = email,
            adminPassword = Password, requirePasswordChange = false
        });
        await Context.ClearCookiesAsync();
        await LoginAsync(email, Password);
        return tenant.GetProperty("id").GetInt32();
    }

    private async Task SignInAsPlatformAdminAsync()
    {
        await Context.ClearCookiesAsync();
        await LoginAsAdminAsync();
    }

    private async Task<Dictionary<string, string>> CategoriesAsync()
    {
        var categories = (await GetAsync("/api/product-categories")).GetProperty("items").EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!, _ => "");
        foreach (var field in (await GetAsync("/api/category-fields")).GetProperty("items").EnumerateArray()
                     .GroupBy(f => f.GetProperty("categoryName").GetString()!))
        {
            categories[field.Key] = string.Join(", ", field.OrderBy(f => f.GetProperty("sortOrder").GetInt32()).Select(f => f.GetProperty("displayLabel").GetString()));
        }
        return categories;
    }

    private async Task<string> RefundReasonsAsync() => string.Join(", ", (await GetAsync("/api/refund-reasons")).GetProperty("items").EnumerateArray()
        .Where(r => r.GetProperty("isActive").GetBoolean()).Select(r => r.GetProperty("name").GetString()));

    [Fact]
    public async Task EachType_StartsWithItsOwnCategoriesFieldsAndRefundReasons()
    {
        await LoginAsAdminAsync();
        await CreateAndSignInAsync("retail");
        const string brandSizeColor = "Brand, Size, Color";
        Assert.Equal(new Dictionary<string, string>
        {
            ["Clothing & Footwear"] = "Brand, Size, Color, Material",
            ["Electronics & Appliances"] = "Brand, Model, Warranty (months), Power or voltage",
            ["Hardware & Parts"] = "Brand, Part number, Size, Fits (compatible models), Warranty (months)",
            ["Home & Kitchen"] = "Brand, Size, Color, Material",
            ["Groceries"] = "Brand, Net weight or volume, Unit",
            ["School & Office"] = brandSizeColor, ["Toys & Gifts"] = brandSizeColor, ["General Merchandise"] = brandSizeColor,
        }, await CategoriesAsync());
        var me = await GetAsync("/api/account/me");
        Assert.Equal("retail", me.GetProperty("businessType").GetString());
        Assert.False(me.GetProperty("tracksExpiry").GetBoolean());
        Assert.Equal("plain", me.GetProperty("welcomeBackground").GetString());
        Assert.Equal("Cashier mistake, Customer changed mind, Damaged or defective, Other, Wrong item, Wrong size, color or fit", await RefundReasonsAsync());

        await SignInAsPlatformAdminAsync();
        await CreateAndSignInAsync("food");
        const string dish = "Serving size, Allergens, Spice level, Vegetarian";
        Assert.Equal(new Dictionary<string, string>
        {
            ["Meals"] = dish, ["Snacks & Sides"] = dish, ["Desserts & Pastries"] = dish,
            ["Drinks"] = "Size, Hot or cold, Allergens",
            ["Packaged Goods"] = "Brand, Net weight or volume, Allergens",
            ["Ingredients & Supplies"] = "Unit, Storage",
        }, await CategoriesAsync());
        Assert.True((await GetAsync("/api/account/me")).GetProperty("tracksExpiry").GetBoolean());
        // The choices reach the product form.
        var drinks = (await GetAsync("/api/product-categories")).GetProperty("items").EnumerateArray().First(c => c.GetProperty("name").GetString() == "Drinks").GetProperty("id").GetInt32();
        var size = (await GetAsync("/api/category-fields")).GetProperty("items").EnumerateArray()
            .First(f => f.GetProperty("categoryId").GetInt32() == drinks && f.GetProperty("displayLabel").GetString() == "Size");
        Assert.Equal("Small, Medium, Large, 12 oz, 16 oz, 22 oz", size.GetProperty("options").GetString());
        Assert.Equal("Cashier mistake, Not available, Order cancelled, Other, Quality complaint, Wrong order", await RefundReasonsAsync());

        await SignInAsPlatformAdminAsync();
        await CreateAndSignInAsync("pharmacy");
        var pharmacy = await CategoriesAsync();
        Assert.Equal(9, pharmacy.Count);
        Assert.StartsWith("Generic Name, Strength", pharmacy["Prescription Drugs"]);
        Assert.Equal("pharmacy", (await GetAsync("/api/account/me")).GetProperty("welcomeBackground").GetString());
        Assert.Equal("Allergy or side effect, Cashier mistake, Customer changed mind, Damaged or defective, Expired or near expiry, Other, Prescription changed, Wrong item",
            await RefundReasonsAsync());
    }

    /// <summary>A shop is set up through the Tenants page, then receives and sells without a pharmacy word on screen.</summary>
    [Fact]
    public async Task Retail_WorksWithoutPharmacyWording()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var email = $"retail-{stamp}@example.com";
        await GotoAppAsync("platform-admin");
        await Page.GetByRole(AriaRole.Button, new() { Name = "New tenant" }).ClickAsync();
        await FillFieldAsync("Business name", $"Shop {stamp}");
        await FillFieldAsync("Email (sign-in)", email);
        await FillFieldAsync("Password", Password);
        await Page.GetByLabel("Ask them to choose their own password the first time they sign in").UncheckAsync();
        // The type has to be chosen.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create tenant" }).ClickAsync();
        await Assertions.Expect(Page.GetByText("Choose what type of business it is.")).ToBeVisibleAsync();
        await SelectOptionAsync("Business type", "Pharmacy");
        await Assertions.Expect(Page.GetByLabel("Track batch numbers and expiry dates")).ToBeCheckedAsync();
        await SelectOptionAsync("Business type", "Retail");
        await Assertions.Expect(Page.GetByLabel("Track batch numbers and expiry dates")).Not.ToBeCheckedAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create tenant" }).ClickAsync();
        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new() { HasTextString = $"Shop {stamp}" });
        await Assertions.Expect(row).ToContainTextAsync("Retail", new() { Timeout = UiTimeoutMs });

        await Context.ClearCookiesAsync();
        await LoginAsync(email, Password);
        var name = $"Desk fan {stamp}";
        await CreateProductViaFormAsync(name, $"FAN-{stamp}");
        var productId = int.Parse(Regex.Match(Page.Url, @"\d+$").Value);

        // Receiving asks for no batch number or expiry date.
        await GotoAppAsync("shipments");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Receive Shipment" }).ClickAsync();
        await PickAutocompleteAsync(Page.GetByLabel("Add a product"), name, name);
        await Assertions.Expect(Page.GetByLabel("Quantity received")).ToBeVisibleAsync();
        await Assertions.Expect(Page.GetByLabel("Batch number")).ToHaveCountAsync(0);
        await Assertions.Expect(Page.GetByLabel("Expiry date")).ToHaveCountAsync(0);
        await AssertNoPharmacyWordsAsync("receiving");
        await FillFieldAsync("Quantity received", "10");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.GetByText("10 units added to stock")).ToBeVisibleAsync(new() { Timeout = UiTimeoutMs });
        await FirstRow.ClickAsync();
        await ExpectTextAsync(Page.GetByTestId("shipment-item"), name);
        await AssertNoPharmacyWordsAsync("the shipment");

        // The same stock, listed as deliveries; stock can be added by hand with no batch number.
        await GotoAppAsync($"medicine-batches/{productId}");
        await Assertions.Expect(Page.GetByText($"Deliveries — {name}")).ToBeVisibleAsync(new() { Timeout = UiTimeoutMs });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add stock" }).ClickAsync();
        await FillFieldAsync("Unit cost", "6");
        await FillFieldAsync("Unit sale price", "12");
        await FillFieldAsync("Quantity", "5");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.Locator(".mud-table-body tr.mud-table-row")).ToHaveCountAsync(2, new() { Timeout = UiTimeoutMs });
        await AssertNoPharmacyWordsAsync("deliveries");

        var sale = await PostAsync("/api/sales/checkout", new { syncId = Guid.NewGuid(), paymentMethod = "Cash", items = new[] { new { productId, quantity = 2, unitPrice = 10m } } });
        Assert.Equal(13m, (await GetAsync($"/api/products/{productId}")).GetProperty("currentStock").GetDecimal());

        await GotoAppAsync("customers");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add customer" }).First.ClickAsync();
        await Assertions.Expect(Page.GetByLabel("Contact number")).ToBeVisibleAsync();
        await Assertions.Expect(Page.GetByLabel("Blood type")).ToHaveCountAsync(0);
        await Assertions.Expect(Page.GetByLabel("Allergies")).ToHaveCountAsync(0);
        await Assertions.Expect(Page.GetByLabel("Medical history")).ToHaveCountAsync(0);

        foreach (var page in new[] { "", "sell", "products", $"products/{productId}", $"products/{productId}?tab=history", "products/new", "products/import",
                     "settings", "category-fields", "product-categories", "refund-reasons", "invoices", "adjustments", "stock-count", "reports", "wholesale", "purchase-orders", "refunds" })
        {
            await GotoAppAsync(page);
            await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await AssertNoPharmacyWordsAsync(page);
        }
        await Assertions.Expect(Page.Locator(".brand-sub")).ToHaveTextAsync("Retail POS");
        Assert.NotEqual(0, sale.GetProperty("invoiceId").GetInt32());
        await AssertNoBlazorErrorAsync();
    }

    private async Task AssertNoPharmacyWordsAsync(string where)
    {
        var text = await Page.Locator("body").InnerTextAsync();
        var found = PharmacyWords.Match(text);
        Assert.False(found.Success, $"\"{(found.Success ? text.Substring(Math.Max(0, found.Index - 40), Math.Min(100, text.Length - Math.Max(0, found.Index - 40))) : "")}\" on {where}");
    }

    /// <summary>Expiry on or off only shows or hides two details: cost, and so profit, comes out the same.</summary>
    [Fact]
    public async Task ExpirySwitch_HidesDetails_AndNeverChangesProfit()
    {
        var profits = new List<decimal>();
        await LoginAsAdminAsync();
        foreach (var tracksExpiry in new[] { true, false })
        {
            await SignInAsPlatformAdminAsync();
            await CreateAndSignInAsync("retail", tracksExpiry);
            var productId = (await PostAsync("/api/products", new { productCode = $"P-{Stamp()}", name = "Rice 5kg", currentCostPrice = 5m, markUpPercentage = 100m, currentSalePrice = 10m, lowStockCount = 0m })).GetProperty("id").GetInt32();
            foreach (var cost in new[] { 5m, 7m })
            {
                await PostAsync("/api/shipments", new
                {
                    syncId = Guid.NewGuid(), statusId = 2,
                    items = new[] { new { productId, quantity = 4m, unitCost = cost, unitSalePrice = 10m, batchNumber = $"LOT-{cost}", expiryDate = DateTime.UtcNow.Date.AddDays(10) } }
                });
            }
            for (var i = 0; i < 3; i++)
                await PostAsync("/api/sales/checkout", new { syncId = Guid.NewGuid(), paymentMethod = "Cash", items = new[] { new { productId, quantity = 2, unitPrice = 10m } } });
            profits.Add((await GetAsync("/api/dashboard/day?utcOffsetMinutes=0")).GetProperty("day").GetProperty("profit").GetDecimal());

            var widgets = (await GetAsync("/api/dashboard")).GetProperty("visibleWidgets").EnumerateArray().Select(w => w.GetString()).ToList();
            await GotoAppAsync($"medicine-batches/{productId}");
            await Assertions.Expect(Page.Locator(".mud-table-body tr.mud-table-row")).ToHaveCountAsync(2, new() { Timeout = UiTimeoutMs });
            await Assertions.Expect(Page.GetByText("LOT-5")).ToHaveCountAsync(tracksExpiry ? 1 : 0);
            Assert.Equal(tracksExpiry, widgets.Any(w => w!.Contains("Expiry", StringComparison.OrdinalIgnoreCase)));
            await GotoAppAsync("shipments");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Receive Shipment" }).ClickAsync();
            await PickAutocompleteAsync(Page.GetByLabel("Add a product"), "Rice", "Rice 5kg");
            await Assertions.Expect(Page.GetByLabel("Quantity received")).ToBeVisibleAsync();
            await Assertions.Expect(Page.GetByLabel("Batch number")).ToHaveCountAsync(tracksExpiry ? 1 : 0);
        }
        Assert.Equal(60m - (4 * 5m + 2 * 7m), profits[0]);
        Assert.Equal(profits[0], profits[1]);
    }

    /// <summary>A changed type changes wording and switches; its categories stay, and the switch keeps saved batches.</summary>
    [Fact]
    public async Task ChangingTheType_KeepsCategories()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var name = $"Change {stamp}";
        var email = $"change-{stamp}@example.com";
        var id = (await PostAsync("/api/platform/tenants", new { tenantName = name, businessType = "pharmacy", firstLocationName = "Main", adminEmail = email, adminPassword = Password, requirePasswordChange = false })).GetProperty("id").GetInt32();

        await GotoAppAsync("platform-admin");
        await Page.Locator("button.tenant-link", new() { HasTextString = name }).ClickAsync(new() { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("#tenantTypeShown")).ToContainTextAsync("Pharmacy · batch numbers and expiry on");
        await Page.Locator(".mud-dialog").GetByRole(AriaRole.Button, new() { Name = "Edit", Exact = true }).ClickAsync();
        await SelectOptionAsync("Business type", "Retail");
        await Assertions.Expect(Page.Locator("#tenantTypeChangeNote")).ToBeVisibleAsync();
        await Page.Locator(".mud-dialog").GetByRole(AriaRole.Button, new() { Name = "Save changes" }).ClickAsync();
        await Assertions.Expect(Page.Locator("#tenantTypeShown")).ToContainTextAsync("Retail · batch numbers and expiry off", new() { Timeout = UiTimeoutMs });

        // An edit that doesn't mention them leaves both as they are; an unknown type is refused, here and when creating.
        var edited = await JsonOf(await Page.APIRequest.PutAsync($"/api/platform/tenants/{id}", new() { DataObject = new { name } }));
        Assert.Equal("retail", edited.GetProperty("businessType").GetString());
        Assert.False(edited.GetProperty("tracksExpiry").GetBoolean());
        Assert.Equal(400, (await Page.APIRequest.PutAsync($"/api/platform/tenants/{id}", new() { DataObject = new { name, businessType = "bank" } })).Status);
        Assert.Equal(400, (await Page.APIRequest.PostAsync("/api/platform/tenants", new() { DataObject = new { tenantName = "No type", firstLocationName = "Main", adminEmail = $"no-{stamp}@example.com", adminPassword = Password } })).Status);

        await Context.ClearCookiesAsync();
        await LoginAsync(email, Password);
        Assert.Equal(9, (await CategoriesAsync()).Count);
        await GotoAppAsync("products");
        await Assertions.Expect(Page.Locator(".brand-sub")).ToHaveTextAsync("Retail POS");
    }
}
