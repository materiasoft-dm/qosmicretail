using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// The lists kept under Settings: adding, editing, switching off, and what is refused (a name already
/// taken, a reason turned round after it was used, the only branch switched off). Each test has its own business.
/// </summary>
public class SettingsRecordsTests : BlazorTestBase
{
    public SettingsRecordsTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private async Task OpenAsync(string path)
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await GotoAppAsync(path);
    }

    private async Task EditAsync(string name)
    {
        await ButtonIn(Row(name), "Edit").ClickAsync();
        await ExpectVisibleAsync(Dialog);
    }

    private Task SaveDialogAsync() => ButtonIn(Dialog, "Save").ClickAsync();

    private ILocator InDialog(string label) => Dialog.GetByLabel(label, new LocatorGetByLabelOptions { Exact = true });

    [Fact]
    public async Task ProductCategory_AddEditSwitchOff_AndANameIsUsedOnce()
    {
        await OpenAsync("product-categories");
        var add = Button("Add Category");

        await add.ClickAsync();
        await Button("Save").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Name is required."));
        await FillFieldAsync("Name", "  Snacks ");
        await FillFieldAsync("Description", "Chips and biscuits");
        await Button("Save").ClickAsync();
        await ExpectTextAsync(Row("Snacks"), "Chips and biscuits");

        // Same name, other case: refused, and what was typed stays.
        await add.ClickAsync();
        await FillFieldAsync("Name", "SNACKS");
        await Button("Save").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("There's already a category named \"Snacks\"."));
        await Assertions.Expect(Field("Name")).ToHaveValueAsync("SNACKS");
        await Button("Cancel").ClickAsync();
        await ExpectCountAsync(Row("Snacks"), 1);

        await EditAsync("Snacks");
        await FillFieldAsync(InDialog("Name"), "Snacks and sweets");
        await InDialog("Active").ClickAsync();
        await SaveDialogAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(Row("Snacks and sweets"), "Inactive");

        // A switched-off category keeps its name, and isn't offered at the till.
        await add.ClickAsync();
        await FillFieldAsync("Name", "Snacks and sweets");
        await Button("Save").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("switched off. Turn it on again instead."));
        await GotoInAppAsync("sell");
        await ExpectVisibleAsync(Page.Locator(".category-chips").GetByText("Vitamins").First);
        await ExpectCountAsync(Page.Locator(".category-chips").GetByText("Snacks and sweets"), 0);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task CategoryField_AddedToACategory_IsAskedForOnItsProducts()
    {
        await OpenAsync("category-fields");
        await ApiPostAsync("/api/product-categories", new { name = "Gadgets" });
        await GotoInAppAsync("settings");
        await GotoInAppAsync("category-fields");

        await Button("Add Field").ClickAsync();
        await ButtonIn(Dialog, "Add field").ClickAsync();
        await ExpectTextAsync(Dialog, "Category and field name are required.");
        await SelectOptionAsync("Category", "Gadgets", Dialog);
        await FillFieldAsync(Dialog.GetByLabel("Field name (code)"), "free_repair");
        await FillFieldAsync(Dialog.GetByLabel("Display label"), "Free repair (months)");
        await ButtonIn(Dialog, "Add field").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(Row("Free repair (months)"), "Gadgets");

        await EditAsync("Free repair (months)");
        await FillFieldAsync(Dialog.GetByLabel("Display label"), "Repair period");
        await SaveDialogAsync();
        await ExpectCountAsync(Dialog, 0);

        // Only that category's fields, and the product form asks for them.
        await SelectOptionAsync("Category", "Gadgets");
        await ExpectCountAsync(Page.Locator(".mud-table-body tr.mud-table-row"), 1);
        await ExpectTextAsync(FirstRow, "Repair period");
        await GotoInAppAsync("products/new");
        await ExpectVisibleAsync(Field("Item name"));
        await SelectOptionAsync("Category", "Gadgets");
        await ExpectVisibleAsync(Field("Repair period"));
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task AdjustmentReason_AddEdit_AndAUsedOneCantTurnRound()
    {
        await OpenAsync("adjustment-reasons");
        await Button("Add Reason").ClickAsync();
        await FillFieldAsync("Name", "Broken in store");
        await Button("Save").ClickAsync();
        var row = Row("Broken in store");
        await ExpectCountAsync(row, 1);

        await Button("Add Reason").ClickAsync();
        await FillFieldAsync("Name", "broken in store");
        await Button("Save").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("There's already a reason named \"Broken in store\"."));
        await Button("Cancel").ClickAsync();

        // Not used yet: the direction may change.
        await ExpectTextAsync(row, "Outbound (-)");
        await EditAsync("Broken in store");
        await InDialog("Inbound (adds stock)").ClickAsync();
        await SaveDialogAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(row, "Inbound (+)");

        var product = await ApiCreateProductAsync("Reason Item", stock: 10);
        var reasons = await ApiGetAsync("/api/adjustment-reasons");
        var id = reasons.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "Broken in store").GetProperty("id").GetInt32();
        await ApiPostAsync("/api/adjustments", new { productId = product, reasonId = id, quantity = 1 });

        await EditAsync("Broken in store");
        await InDialog("Inbound (adds stock)").ClickAsync();
        await SaveDialogAsync();
        await ExpectTextAsync(Dialog, "has already been used, so it can't switch between adding and removing stock");
        await ButtonIn(Dialog, "Cancel").ClickAsync();

        // Its other details still can.
        await EditAsync("Broken in store");
        await FillFieldAsync(InDialog("Description"), "Dropped or crushed");
        await SaveDialogAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(row, "Dropped or crushed");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task RefundReason_AddEditSwitchOff_AndANameIsUsedOnce()
    {
        await OpenAsync("refund-reasons");
        await Button("Add Reason").ClickAsync();
        await SaveDialogAsync();
        await ExpectTextAsync(Dialog, "Name is required.");
        await FillFieldAsync(InDialog("Name"), "Wrong item bought");
        await SaveDialogAsync();
        await ExpectCountAsync(Row("Wrong item bought"), 1);

        await Button("Add Reason").ClickAsync();
        await FillFieldAsync(InDialog("Name"), "WRONG ITEM bought");
        await SaveDialogAsync();
        await ExpectTextAsync(Dialog, "There's already a reason named \"Wrong item bought\".");
        await ButtonIn(Dialog, "Cancel").ClickAsync();

        await EditAsync("Wrong item bought");
        await InDialog("Active").ClickAsync();
        await SaveDialogAsync();
        await ExpectTextAsync(Row("Wrong item bought"), "Inactive");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Supplier_SearchEditSwitchOff_AndANameIsUsedOnce()
    {
        await OpenAsync("suppliers");
        await ApiCreateSupplierAsync("Alpha Trading");
        await ApiCreateSupplierAsync("Beta Supplies");

        await Button("Add Supplier").ClickAsync();
        await FillFieldAsync(InDialog("Supplier name"), "alpha trading");
        await SaveDialogAsync();
        await ExpectTextAsync(Dialog, "There's already a supplier named \"Alpha Trading\".");
        await ButtonIn(Dialog, "Cancel").ClickAsync();

        await SearchAsync("Search suppliers...", "beta");
        await ExpectCountAsync(Page.Locator(".mud-table-body tr.mud-table-row"), 1);
        await EditAsync("Beta Supplies");
        await FillFieldAsync(InDialog("Supplier name"), "Beta Medical");
        await InDialog("Active").ClickAsync();
        await SaveDialogAsync();
        await ExpectTextAsync(Row("Beta Medical"), "Inactive");

        await SearchAsync("Search suppliers...", "nobody");
        await ExpectVisibleAsync(Page.GetByText("No suppliers found."));
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Branch_AddEdit_AndTheOnlyActiveOneStaysOn()
    {
        await OpenAsync("locations");

        await EditAsync("Main");
        await InDialog("Active").ClickAsync();
        await SaveDialogAsync();
        await ExpectTextAsync(Dialog, "This is your only active branch");
        await ButtonIn(Dialog, "Cancel").ClickAsync();

        await Button("Add Location").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("Branch name"), "main");
        await ButtonIn(Dialog, "Add branch").ClickAsync();
        await ExpectTextAsync(Dialog, "There's already a branch named \"Main\".");
        await FillFieldAsync(Dialog.GetByLabel("Branch name"), "Uptown");
        await FillFieldAsync(Dialog.GetByLabel("City / town"), "Taguig");
        await FillFieldAsync(Dialog.GetByLabel("Monthly sales target (₱)"), "150000");
        await ButtonIn(Dialog, "Add branch").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(Row("Uptown"), "Taguig");
        await ExpectTextAsync(Row("Uptown"), "₱150,000.00");

        // With a second one open, the first can be switched off.
        await EditAsync("Main");
        await InDialog("Active").ClickAsync();
        await SaveDialogAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(Row("Main"), "Inactive");
        await AssertNoBlazorErrorAsync();
    }
}
