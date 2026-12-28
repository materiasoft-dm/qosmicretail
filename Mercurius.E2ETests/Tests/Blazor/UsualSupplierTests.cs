using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Where items are usually bought: set for a category or an item, looked up in Products and Suppliers, and proposed on orders.</summary>
public class UsualSupplierTests : BlazorTestBase
{
    public UsualSupplierTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Content => Page.Locator("article.content");
    private ILocator Lines => Page.Locator(".po-line");
    // What a MudSelect shows isn't in its input.
    private Task ExpectChosenAsync(string label, string option, ILocator? within = null) =>
        ExpectTextAsync((within ?? Content).Locator(".mud-select").Filter(new() { Has = Page.Locator($"label:has-text('{label}')") }).First, option);

    private async Task SellAsync(int product, int quantity) => await ApiPostAsync("/api/sales/offline-sync", new
    {
        syncId = Guid.NewGuid(), createdAtUtc = DateTime.UtcNow.AddDays(-1), paymentMethod = "Cash", amountReceived = quantity * 10m, items = new[] { new { productId = product, quantity, unitPrice = 10m } }
    });

    private async Task SetAsync(int product, int? categoryId, int? supplierId)
    {
        var detail = await ApiGetAsync($"/api/products/{product}");
        await ApiPutAsync($"/api/products/{product}/details", new { baseDetailsVersion = detail.GetProperty("detailsVersion").GetInt32(), details = new { name = detail.GetProperty("name").GetString(), productCategoryId = categoryId, supplierId } });
    }

    [Fact]
    public async Task ItIsSetForACategory_OrForOneItem_AndProposedOnOrders()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiCreateSupplierAsync("Norvic");
        await ApiCreateSupplierAsync("RK Pharma");
        var category = (await ApiPostAsync("/api/product-categories", new { name = "Branded" })).GetProperty("id").GetInt32();
        var (biogesic, neozep, bandage) = (await ApiCreateProductAsync("Biogesic"), await ApiCreateProductAsync("Neozep"), await ApiCreateProductAsync("Bandage"));
        await SetAsync(biogesic, category, null);
        await SetAsync(neozep, category, null);

        // For the category.
        await GotoAppAsync("product-categories");
        await Row("Branded").GetByRole(AriaRole.Button).ClickAsync();
        await SelectOptionAsync("Usual supplier", "Norvic", Dialog);
        await ButtonIn(Dialog, "Save").ClickAsync();
        await ExpectTextAsync(Row("Branded"), "Norvic");

        // For one item, which otherwise has the category's.
        await GotoInAppAsync($"products/{neozep}");
        await ExpectChosenAsync("Usual supplier", "Norvic (from the category)");
        await SelectOptionAsync("Usual supplier", "RK Pharma");
        await Button("Save changes").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Product saved."));

        await GotoInAppAsync("suppliers");
        await ExpectTextAsync(Row("RK Pharma"), "1");
        await Row("Norvic").GetByRole(AriaRole.Link, new() { Name = "1", Exact = true }).ClickAsync();
        await ExpectCountAsync(Page.Locator(".mud-table-body tr.mud-table-row"), 1);
        await ExpectTextAsync(Row("Biogesic"), "Norvic");
        await SelectOptionAsync("Usual supplier", "No supplier");
        await ExpectVisibleAsync(Row("Bandage"));
        await ExpectCountAsync(Page.Locator(".mud-table-body tr.mud-table-row"), 1);
        await SelectOptionAsync("Usual supplier", "RK Pharma");
        await ExpectVisibleAsync(Row("Neozep"));

        // An order takes the supplier of its first item, and keeps the one it has.
        await GotoInAppAsync("purchase-orders/new");
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), "Bandage", "Bandage");
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), "Biogesic", "Biogesic");
        await ExpectCountAsync(Lines, 2);
        await ExpectChosenAsync("Supplier", "Norvic");
        await PickAutocompleteAsync(Page.GetByLabel("Add an item"), "Neozep", "Neozep");
        await ExpectCountAsync(Lines, 3);
        await ExpectChosenAsync("Supplier", "Norvic");
        await Button("Save draft").ClickAsync();
        await Assertions.Expect(Page).ToHaveURLAsync(new Regex(@"/purchase-orders/\d+$"), new() { Timeout = UiTimeoutMs });

        // The dashboard's Quick order puts an item on the draft for its supplier, else on a new one.
        await GotoInAppAsync("");
        await Page.GetByTestId("quick-order-add").ClickAsync();
        await PickAutocompleteAsync(Dialog.GetByLabel("Item"), "Neozep", "Neozep");
        await ExpectChosenAsync("Supplier", "RK Pharma", Dialog);
        await Dialog.GetByLabel("Item").FillAsync("");
        await PickAutocompleteAsync(Dialog.GetByLabel("Item"), "Biogesic", "Biogesic");
        await ExpectChosenAsync("Purchase order", "Norvic", Dialog);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task AnItemsSupplier_IsShownByItsName_AlsoAfterItWasSwitchedOff()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiCreateSupplierAsync("Norvic");
        var rk = await ApiCreateSupplierAsync("RK Pharma");
        var category = (await ApiPostAsync("/api/product-categories", new { name = "Branded" })).GetProperty("id").GetInt32();
        var neozep = await ApiCreateProductAsync("Neozep");
        await SetAsync(neozep, category, rk);

        // The page has the item before it has the list of suppliers. Choosing from the list means that it has both.
        await GotoAppAsync($"products/{neozep}");
        await SelectOptionAsync("Usual supplier", "Norvic");
        await SelectOptionAsync("Usual supplier", "RK Pharma");
        await ExpectChosenAsync("Usual supplier", "RK Pharma");

        await ApiPutAsync($"/api/suppliers/{rk}", new { name = "RK Pharma", isActive = false });
        await GotoAppAsync($"products/{neozep}");
        await ExpectChosenAsync("Category", "Branded"); // both lists are in
        await ExpectChosenAsync("Usual supplier", "RK Pharma");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task LowStockList_IsForOneSupplierAtATime()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var (norvic, rk) = (await ApiCreateSupplierAsync("Norvic"), await ApiCreateSupplierAsync("RK Pharma"));
        foreach (var (name, supplier) in new[] { ("Biogesic", (int?)norvic), ("Neozep", norvic), ("Amlodipine", rk), ("Bandage", null) })
        {
            var product = await ApiCreateProductAsync(name, stock: 30);
            await SetAsync(product, null, supplier);
            await SellAsync(product, 30);
        }
        var items = Dialog.Locator(".lsd-list li:not(.lsd-heading)");
        var add = Page.Locator("#addLowStockItems");

        // It opens on the supplier with the most of them, who becomes the order's.
        await Page.SetViewportSizeAsync(390, 844);
        await GotoAppAsync("purchase-orders/new?lowStock=true");
        await ExpectChosenAsync("Usual supplier", "Norvic (2)", Dialog);
        await ExpectCountAsync(items, 2);
        await SelectOptionAsync("Usual supplier", "All (4)", Dialog);
        await ExpectCountAsync(items, 4);
        await items.Filter(new() { HasTextString = "Neozep" }).GetByRole(AriaRole.Checkbox).ClickAsync();
        await SelectOptionAsync("Usual supplier", "No usual supplier (1)", Dialog);
        await ExpectTextAsync(items, "Bandage");
        await SelectOptionAsync("Usual supplier", "Norvic (2)", Dialog);
        await ExpectTextAsync(add, "Add 1 item"); // what was unticked stays so
        await add.ClickAsync();
        await ExpectCountAsync(Lines, 1);
        await ExpectChosenAsync("Supplier", "Norvic");

        // On an order that has a supplier, the list is that one's.
        await SelectOptionAsync("Supplier", "RK Pharma");
        await Page.Locator("#addLowStock").ClickAsync();
        await ExpectChosenAsync("Usual supplier", "RK Pharma (1)", Dialog);
        await ExpectTextAsync(items, "Amlodipine");
        await add.ClickAsync();
        await ExpectCountAsync(Lines, 2);
        await AssertNoBlazorErrorAsync();
    }
}
