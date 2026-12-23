using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>The till, beyond a plain card sale (SalesTests), discounts (DiscountTests) and offline (BlazorOfflineTests).</summary>
public class SellPageTests : BlazorTestBase
{
    public SellPageTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private ILocator Search => Page.Locator("#sellSearch");
    private ILocator Ticket => Page.Locator("#ticketPanel, .ticket-panel").First;
    private ILocator Line(string name) => Page.Locator(".ticket-line").Filter(new LocatorFilterOptions { HasTextString = name });
    private ILocator Tile(string name) => Page.Locator(".sell-card").Filter(new LocatorFilterOptions { HasTextString = name });

    private async Task FindAsync(string text)
    {
        await Search.FillAsync(text);
        await Page.WaitForTimeoutAsync(400); // the page waits for typing to stop
    }

    [Fact]
    public async Task CashSale_FromScanToReceipt()
    {
        await Context.AddInitScriptAsync("window.print = () => {}");
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiPostAsync("/api/products", new { name = "Vitamin C 500mg", productCode = "VITC", barcode = "4800123456789", currentCostPrice = 5, currentSalePrice = 12.5m });
        var syrup = await ApiCreateProductAsync("Cough Syrup", price: 85, stock: 6);
        await ApiPostAsync("/api/customers", new { firstName = "Maria", lastName = "Santos", contactNumber = "09171234567" });
        await GotoAppAsync("sell");

        // A scanner types the code and presses Enter: the item goes straight on, and the box is ready for the next.
        await Search.FillAsync("4800123456789");
        await Search.PressAsync("Enter");
        await ExpectCountAsync(Line("Vitamin C 500mg"), 1);
        await Assertions.Expect(Search).ToHaveValueAsync("", new() { Timeout = UiTimeoutMs });
        await Search.FillAsync("vitc");
        await Search.PressAsync("Enter");
        await ExpectTextAsync(ButtonIn(Line("Vitamin C 500mg"), "Edit quantity"), "2");
        await Assertions.Expect(Search).ToHaveValueAsync("", new() { Timeout = UiTimeoutMs });
        await Search.FillAsync("no such code");
        await Search.PressAsync("Enter");
        await ExpectVisibleAsync(Page.GetByText("No product matches \"no such code\"."));

        // Quantities on the line, and typed in the item's own window.
        await FindAsync("Cough");
        await Tile("Cough Syrup").ClickAsync();
        await ButtonIn(Line("Cough Syrup"), "Increase quantity").ClickAsync();
        await ButtonIn(Line("Vitamin C 500mg"), "Decrease quantity").ClickAsync();
        await ExpectTextAsync(Ticket, "₱182.50");
        await ButtonIn(Line("Vitamin C 500mg"), "Edit quantity").ClickAsync();
        await FillFieldAsync(Dialog.GetByLabel("Quantity", new() { Exact = true }), "4");
        await ButtonIn(Dialog, "Apply").ClickAsync();
        await ExpectCountAsync(Dialog, 0);
        await ExpectTextAsync(Ticket, "₱220.00");

        await PickAutocompleteAsync(Page.GetByLabel("Customer (optional)"), "Maria", "Maria Santos");
        await FillFieldAsync("Notes", "Deliver at 5");
        await ButtonIn(Ticket, "Charge ₱220.00").ClickAsync();

        // Too little cash can't be charged; the suggested notes start at the exact amount.
        var charge = ButtonIn(Dialog, "Charge Cash");
        await Dialog.GetByLabel("Cash received").FillAsync("200");
        await Assertions.Expect(charge).ToBeDisabledAsync();
        await ExpectVisibleAsync(ButtonIn(Dialog, "₱220.00"));
        await ButtonIn(Dialog, "₱500.00").ClickAsync();
        await ExpectTextAsync(Dialog, "₱280.00");
        await charge.ClickAsync();
        await ExpectCountAsync(Dialog, 0);

        await ExpectTextAsync(Page.GetByTestId("last-sale"), "₱220.00");
        var receipt = await Page.RunAndWaitForPopupAsync(() => Button("Print receipt").ClickAsync());
        await ExpectTextAsync(receipt.Locator("body"), "Cough Syrup");
        await ExpectTextAsync(receipt.Locator("body"), "280.00");
        await receipt.CloseAsync();

        // On the invoice, with who bought it, and off the shelf.
        await GotoInAppAsync("invoices");
        await ExpectTextAsync(FirstRow, "Maria Santos");
        await ButtonOrLink(FirstRow, "View").ClickAsync();
        var invoice = Page.Locator("article.content");
        await ExpectTextAsync(invoice, "Vitamin C 500mg");
        await ExpectTextAsync(invoice, "Deliver at 5");
        await ExpectTextAsync(invoice, "₱220.00");
        Assert.Equal(4m, (await ApiGetAsync($"/api/products/{syrup}")).GetProperty("currentStock").GetDecimal());
        await AssertNoBlazorErrorAsync();
    }

    private static ILocator ButtonOrLink(ILocator scope, string name) => scope.Locator($"[aria-label='{name}']").First;

    [Fact]
    public async Task Browse_ByCategoryAndView_AndClearTheTicket()
    {
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        await ApiPostAsync("/api/product-categories", new { name = "Cold drinks" });
        var categories = await ApiGetAsync("/api/product-categories");
        var drinks = categories.GetProperty("items").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Cold drinks").GetProperty("id").GetInt32();
        await ApiPostAsync("/api/products", new { name = "Iced Tea", productCode = "TEA", currentCostPrice = 10, currentSalePrice = 25, productCategoryId = drinks });
        await ApiCreateProductAsync("Bandage", price: 15);
        await GotoAppAsync("sell");

        await ExpectVisibleAsync(Tile("Bandage"));
        await Page.Locator(".category-chips").GetByText("Cold drinks").ClickAsync();
        await ExpectCountAsync(Tile("Bandage"), 0);
        await Tile("Iced Tea").ClickAsync();
        await Page.Locator(".category-chips").GetByText("All", new() { Exact = true }).ClickAsync();
        await ExpectVisibleAsync(Tile("Bandage"));

        // The list view is remembered on this device.
        await Button("List").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Iced Tea (1 in cart)"));
        await ExpectCountAsync(Page.Locator(".sell-card"), 0);
        await Page.GetByText("Bandage", new() { Exact = false }).First.ClickAsync();
        await ExpectCountAsync(Line("Bandage"), 1);

        await ButtonIn(Line("Iced Tea"), "Remove line").ClickAsync();
        await ExpectCountAsync(Page.Locator(".ticket-line"), 1);
        await Button("Clear").ClickAsync();
        await ExpectVisibleAsync(Page.GetByText("Ticket is empty"));
        await Assertions.Expect(Button("Charge")).ToBeDisabledAsync();

        await GotoInAppAsync("products");
        await GotoInAppAsync("sell");
        await ExpectVisibleAsync(Page.GetByText("Bandage").First);
        await ExpectCountAsync(Page.Locator(".sell-card"), 0);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>On a phone the ticket is below every product: a bar at the bottom shows the total and goes to it.</summary>
    [Fact]
    public async Task OnAPhone_TheTicketBar_ShowsTheTotalAndGoesToTheTicket()
    {
        await Page.SetViewportSizeAsync(390, 844);
        await LoginAsAdminAsync();
        await SignInToNewBusinessAsync();
        for (var i = 1; i <= 14; i++) await ApiCreateProductAsync($"Phone Item {i:00}", price: 20);
        await GotoAppAsync("sell");
        await ExpectVisibleAsync(Tile("Phone Item 01"));
        var bar = Page.Locator("#ticketBar");
        await ExpectCountAsync(bar, 0);

        await Tile("Phone Item 01").ClickAsync();
        await ExpectTextAsync(bar, "1 item");
        await Tile("Phone Item 02").ClickAsync();
        await ExpectTextAsync(bar, "2 items");
        await ExpectTextAsync(bar, "₱40.00");
        await Assertions.Expect(bar).ToBeInViewportAsync();
        await Assertions.Expect(Line("Phone Item 01")).Not.ToBeInViewportAsync();

        await bar.ClickAsync();
        await Assertions.Expect(Line("Phone Item 01")).ToBeInViewportAsync(new() { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }
}
