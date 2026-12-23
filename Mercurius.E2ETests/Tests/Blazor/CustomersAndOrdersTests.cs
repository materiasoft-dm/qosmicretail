using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>Editing customers, the refunds list, and what the wholesale form and payments refuse.</summary>
public class CustomersAndOrdersTests : BlazorTestBase
{
    public CustomersAndOrdersTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Rows => Page.Locator(".mud-table-body tr.mud-table-row");

    [Fact]
    public async Task Customer_IsEditedAndSwitchedOff_AndNoLongerOfferedAtTheTill()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiPostAsync("/api/customers", new { firstName = "Ana", lastName = "Reyes", contactNumber = "09170001111" });
        await ApiPostAsync("/api/customers", new { firstName = "Ben", lastName = "Cruz", contactNumber = "09170002222" });
        await GotoAppAsync("customers");

        await Button("Add Customer").ClickAsync();
        await ButtonIn(Dialog, "Add customer").ClickAsync();
        await ExpectTextAsync(Dialog, "First and last name are required.");
        await ButtonIn(Dialog, "Cancel").ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await SearchAsync("Search by name, phone, email or ID...", "0001111");
        await ExpectCountAsync(Rows, 1);
        await FirstRow.ClickAsync();
        await Assertions.Expect(Dialog.GetByLabel("First name")).ToHaveValueAsync("Ana", new() { Timeout = UiTimeoutMs });
        await FillFieldAsync(Dialog.GetByLabel("Last name"), "Reyes-Lim");
        await FillFieldAsync(Dialog.GetByLabel("Email"), "ana@example.com");
        await FillFieldAsync(Dialog.GetByLabel("Allergies"), "Penicillin");
        await Dialog.GetByLabel("Active", new() { Exact = true }).ClickAsync();
        await Dialog.Locator(".mud-dialog-actions button").Last.ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(FirstRow, "Reyes-Lim");
        await ExpectTextAsync(FirstRow, "ana@example.com");
        await ExpectTextAsync(FirstRow, "Inactive");
        await FirstRow.ClickAsync();
        await Assertions.Expect(Dialog.GetByLabel("Allergies")).ToHaveValueAsync("Penicillin", new() { Timeout = UiTimeoutMs });

        var offered = await ApiGetAsync("/api/sales/customers");
        Assert.DoesNotContain("Reyes-Lim", offered.GetRawText());
        Assert.Contains("Cruz", offered.GetRawText());
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Refunds_ListEachRefund_AndOpenItsInvoice()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        var product = await ApiCreateProductAsync("Returned Item", price: 30, stock: 5);
        var sale = await ApiPostAsync("/api/sales/checkout", new
        {
            syncId = Guid.NewGuid(), paymentMethod = "Cash", amountReceived = 60, items = new[] { new { productId = product, quantity = 2, unitPrice = 30 } }
        });
        var invoice = sale.GetProperty("invoiceId").GetInt32();
        var reason = (await ApiPostAsync("/api/refund-reasons", new { name = "Damaged box" })).GetProperty("id").GetInt32();
        var line = (await ApiGetAsync($"/api/invoice-list/{invoice}")).GetProperty("items")[0].GetProperty("invoiceItemId").GetInt32();
        await ApiPostAsync("/api/invoice-list/refund", new { invoiceItemId = line, quantity = 1, refundReasonId = reason, restock = false });

        await GotoAppAsync("refunds");
        await ExpectCountAsync(Rows, 1);
        foreach (var text in new[] { "Returned Item", "Damaged box", "₱30.00", "Not restocked", sale.GetProperty("invoiceNumber").GetString()! })
        {
            await ExpectTextAsync(FirstRow, text);
        }
        await SearchAsync("Search by refund # or invoice #...", "ZZZ");
        await ExpectVisibleAsync(Page.GetByText("No refunds found."));
        await SearchAsync("Search by refund # or invoice #...", sale.GetProperty("invoiceNumber").GetString()!);
        await FirstRow.ClickAsync();
        await Page.WaitForURLAsync($"**/invoices/{invoice}", new() { Timeout = UiTimeoutMs });
        await ExpectTextAsync(Page.Locator("article.content"), "Damaged box");
        // Not put back on the shelf.
        Assert.Equal(3m, (await ApiGetAsync($"/api/products/{product}")).GetProperty("currentStock").GetDecimal());
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Wholesale_RefusesWhatDoesntAddUp()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiCreateProductAsync("Bulk Item", price: 20, stock: 50, wholesalePrice: 15);
        await ApiPostAsync("/api/customers", new { firstName = "Lito", lastName = "Trading" });
        await GotoAppAsync("wholesale/new");
        var create = Button("Create wholesale order");
        var error = Page.Locator("article.content .mud-alert");

        await create.ClickAsync();
        await ExpectTextAsync(error, "Choose the customer this order is for.");
        await PickAutocompleteAsync(Page.GetByLabel("Customer"), "Lito", "Lito Trading");
        await create.ClickAsync();
        await ExpectTextAsync(error, "Add at least one product with a quantity above zero.");
        await PickAutocompleteAsync(Page.GetByLabel("Product 1"), "Bulk", "Bulk Item");
        await FillFieldAsync("Quantity", "2");
        await FillFieldAsync("Amount paid now", "31");
        await create.ClickAsync();
        await ExpectTextAsync(error, "The amount paid can't be more than the order total.");
        await FillFieldAsync("Amount paid now", "10");
        await create.ClickAsync();
        await Page.WaitForURLAsync(new System.Text.RegularExpressions.Regex(@"/wholesale/\d+$"), new() { Timeout = UiTimeoutMs });

        // Neither can a payment be more than what is owed (₱20).
        await FillFieldAsync("Amount received", "25");
        await Button("Record payment").ClickAsync();
        await ExpectVisibleAsync(error);
        await ExpectTextAsync(Page.Locator("article.content"), "₱20.00");
        await AssertNoBlazorErrorAsync();
    }
}
