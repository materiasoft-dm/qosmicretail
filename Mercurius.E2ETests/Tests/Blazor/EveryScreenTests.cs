using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// Opens every screen of the app, on a computer and on a phone, in a business that has some of everything:
/// it must show its content with no error, no failed request and nothing sticking out sideways.
/// A new page has to be added to <see cref="Screens"/>, or <see cref="EveryPage_IsInTheList"/> fails.
/// </summary>
public class EveryScreenTests : BlazorTestBase
{
    public EveryScreenTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    /// <param name="Route">The page's @page address; {name:int} is filled in with the shop's own record.</param>
    /// <param name="Shows">Text that is only there once the page has its data.</param>
    private sealed record Screen(string Route, string Shows, bool PlatformAdminOnly = false);

    private static readonly Screen[] Screens =
    {
        new("/", "Sales overview"),
        new("/sell", "Ticket is empty"),
        new("/invoices", "INV-"),
        new("/invoices/{Id:int}", "Screen Item"),
        new("/refunds", "Screen Item"),
        new("/customers", "Screen Customer"),
        new("/gcash", "GCash"),
        new("/gcash/deposits", "deposits"),
        new("/products", "Screen Item"),
        new("/products/new", "Create product"),
        new("/products/import", "CSV"),
        new("/products/{Id:int}", "Screen Item"),
        new("/products/{Id:int}/edit", "Save"),
        new("/medicine-batches/{ProductId:int}", "Screen Item"),
        new("/purchase-orders", "Screen Supplier"),
        new("/purchase-orders/new", "Supplier"),
        new("/purchase-orders/{Id:int}", "Screen Item"),
        new("/purchase-orders/{Id:int}/edit", "Screen Item"),
        new("/shipments", "Screen Supplier"),
        new("/shipments/{Id:int}", "Screen Item"),
        new("/shipments/added-stock", "Nothing to check"),
        new("/adjustments", "Screen Item"),
        new("/stock-approvals", "Nothing is waiting"),
        new("/stock-count", "Monthly Stock Count"),
        new("/wholesale", "WS-"),
        new("/wholesale/new", "New wholesale order"),
        new("/wholesale/{Id:int}", "Screen Item"),
        new("/reports", "Top-selling items"),
        new("/reports/top-items", "Screen Item"),
        new("/reports/item-sales", "Item sales history"),
        new("/reports/supplier-prices", "Screen Item"),
        new("/settings", "Product Categories"),
        new("/account/settings", "Your details"),
        new("/product-categories", "Vitamins"),
        new("/category-fields", "Field name"),
        new("/locations", "Main"),
        new("/suppliers", "Screen Supplier"),
        new("/adjustment-reasons", "Screen Loss"),
        new("/refund-reasons", "Screen Reason"),
        new("/discounts", "Discounts"),
        new("/tax", "VAT"),
        new("/users-admin", "owner-"),
        new("/roles-manager", "Administrator"),
        new("/audit-trail", "Screen Item"),
        new("/loyverse-sync", "Loyverse"),
        new("/receipt-reader", "Claude"),
        new("/receipt-names", "Receipt names"),
        new("/claude-connection", "Claude"),
        new("/appearance", "Appearance"),
        new("/install", "Install"),
        new("/downloads", "Install"),
        new("/outbox", "Nothing waiting"),
        new("/not-found", "Page not found"),
        new("/database-backups", "Database Backups", PlatformAdminOnly: true),
        new("/logs", "Logs", PlatformAdminOnly: true),
        new("/platform-admin", "Tenants", PlatformAdminOnly: true),
    };

    [Fact]
    public void EveryPage_IsInTheList()
    {
        var pages = AppPages.RouteTemplates(Fixture.Server.AppDirectory);
        Assert.True(pages.Count > 40, $"Only {pages.Count} pages found.");
        Assert.Equal(pages.OrderBy(p => p), Screens.Select(s => s.Route).OrderBy(p => p));
    }

    [Theory]
    [InlineData(1366, 768)]
    [InlineData(390, 844)]
    public async Task EveryScreen_Opens_WithNothingWrong(int width, int height)
    {
        await Page.SetViewportSizeAsync(width, height);
        var problems = new List<string>();
        var where = "";
        var lastRequest = Environment.TickCount64;
        bool Ours(string url) => url.StartsWith(BaseUrl);
        void Busy() => Volatile.Write(ref lastRequest, Environment.TickCount64);
        Page.Request += (_, _) => Busy();
        Page.RequestFinished += (_, _) => Busy();
        Page.Response += (_, r) => { if (Ours(r.Url) && r.Status >= 400) problems.Add($"{where}: {r.Request.Method} {r.Url} answered {r.Status}"); };
        Page.PageError += (_, e) => problems.Add($"{where}: script error: {e}");
        // Fonts and icons from other servers may be out of reach where the tests run.
        Page.Console += (_, m) =>
        {
            if (m.Type == "error" && (m.Location.Length == 0 || m.Location.Contains(BaseUrl))) problems.Add($"{where}: console: {m.Text}");
        };

        async Task OpenAllAsync(IEnumerable<Screen> screens, Func<string, string> address)
        {
            foreach (var screen in screens)
            {
                var path = address(screen.Route).TrimStart('/');
                where = "/" + path;
                await GotoInAppAsync(path);
                var content = Page.Locator("article.content");
                try
                {
                    await Assertions.Expect(content).ToContainTextAsync(screen.Shows, new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
                }
                catch (PlaywrightException)
                {
                    problems.Add($"{where}: \"{screen.Shows}\" isn't there. The page says: {(await content.InnerTextAsync()).ReplaceLineEndings(" ")}");
                }
                // Until it has stopped asking the server for things.
                while (Environment.TickCount64 - Volatile.Read(ref lastRequest) < 300) await Page.WaitForTimeoutAsync(50);
                if (await Page.Locator("#pageError").CountAsync() > 0) problems.Add($"{where}: the page broke: {await Page.Locator("#pageError").InnerTextAsync()}");
                if (await Page.Locator("#blazor-error-ui").IsVisibleAsync()) problems.Add($"{where}: the app broke");
                var sideways = await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth");
                if (sideways > 1) problems.Add($"{where}: {sideways}px wider than the screen");
                problems.AddRange((await Page.EvaluateAsync<string[]>("""
                    () => [...document.querySelectorAll('article.content button, article.content a')]
                        .filter(b => b.offsetParent && b.tabIndex >= 0 && !(b.innerText || '').trim() && !b.getAttribute('aria-label') && !b.title && !b.querySelector('img[alt]:not([alt=""])'))
                        .map(b => b.outerHTML.slice(0, 160))
                    """)).Select(b => $"{where}: a button with no name: {b}"));
            }
        }

        await LoginAsAdminAsync();
        await GotoAppAsync("settings");
        await OpenAllAsync(Screens.Where(s => s.PlatformAdminOnly), route => route);

        where = "signing in";
        await SignInToNewBusinessAsync();
        var shop = await FillShopAsync();
        await GotoAppAsync("settings");
        await OpenAllAsync(Screens.Where(s => !s.PlatformAdminOnly), route =>
            route.Contains('{') ? System.Text.RegularExpressions.Regex.Replace(route, @"\{\w+:int\}", shop[route].ToString()) : route);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // One of everything, and the record each page with an id opens.
    private async Task<Dictionary<string, int>> FillShopAsync()
    {
        var product = await ApiCreateProductAsync("Screen Item", price: 12.5m, stock: 40, wholesalePrice: 11);
        var supplier = await ApiCreateSupplierAsync("Screen Supplier");
        await ApiPostAsync("/api/customers", new { firstName = "Screen", lastName = "Customer", contactNumber = "09170000000" });
        var customer = (await ApiGetAsync("/api/customers?search=Screen")).GetProperty("items")[0].GetProperty("id").GetInt32();

        var sale = (await ApiPostAsync("/api/sales/checkout", new
        {
            syncId = Guid.NewGuid(), paymentMethod = "Cash", amountReceived = 100, items = new[] { new { productId = product, quantity = 3, unitPrice = 12.5m } }
        })).GetProperty("invoiceId").GetInt32();
        var refundReason = (await ApiPostAsync("/api/refund-reasons", new { name = "Screen Reason" })).GetProperty("id").GetInt32();
        var soldLine = (await ApiGetAsync($"/api/invoice-list/{sale}")).GetProperty("items")[0].GetProperty("invoiceItemId").GetInt32();
        await ApiPostAsync("/api/invoice-list/refund", new { invoiceItemId = soldLine, quantity = 1, refundReasonId = refundReason, restock = true });

        var loss = (await ApiPostAsync("/api/adjustment-reasons", new { name = "Screen Loss", isInbound = false })).GetProperty("id").GetInt32();
        await ApiPostAsync("/api/adjustments", new { productId = product, reasonId = loss, quantity = 2, note = "Dropped" });

        var orderLines = new[] { new { productId = product, quantity = 10, estimatedUnitCost = 5 } };
        var order = (await ApiPostAsync("/api/purchase-orders", new { supplierId = supplier, notes = "Call first", lines = orderLines })).GetProperty("id").GetInt32();
        await ApiPostAsync("/api/purchase-orders", new { draft = true, supplierId = supplier, lines = orderLines });
        var shipment = (await ApiPostAsync("/api/shipments", new
        {
            syncId = Guid.NewGuid(), statusId = 2, supplierId = supplier, trackingNumber = "TRK-1",
            items = new[] { new { productId = product, quantity = 5, unitCost = 5, unitSalePrice = 12.5m, batchNumber = "LOT-1", expiryDate = "2030-01-31" } }
        })).GetProperty("id").GetInt32();
        var wholesale = (await ApiPostAsync("/api/wholesale", new
        {
            syncId = Guid.NewGuid(), customerId = customer, amountPaid = 11, lines = new[] { new { productId = product, quantity = 4 } }
        })).GetProperty("id").GetInt32();

        return new()
        {
            ["/invoices/{Id:int}"] = sale,
            ["/products/{Id:int}"] = product,
            ["/products/{Id:int}/edit"] = product,
            ["/medicine-batches/{ProductId:int}"] = product,
            ["/purchase-orders/{Id:int}"] = order,
            ["/purchase-orders/{Id:int}/edit"] = order,
            ["/shipments/{Id:int}"] = shipment,
            ["/wholesale/{Id:int}"] = wholesale,
        };
    }

    /// <summary>An address of a record that isn't there (deleted, or another business's) says so, on every page that opens one.</summary>
    [Fact]
    public async Task UnknownRecords_SayTheyDontExist()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("settings");
        foreach (var screen in Screens.Where(s => s.Route.Contains('{')))
        {
            await GotoInAppAsync(System.Text.RegularExpressions.Regex.Replace(screen.Route, @"\{\w+:int\}", "987654321").TrimStart('/'));
            await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("doesn't exist|no longer exists|not found", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
            await AssertNoBlazorErrorAsync();
        }

        // A mistyped address, opened directly.
        await Page.GotoAsync("/no-such-page");
        await ExpectVisibleAsync(Page.GetByText("Page not found").First);
    }
}
