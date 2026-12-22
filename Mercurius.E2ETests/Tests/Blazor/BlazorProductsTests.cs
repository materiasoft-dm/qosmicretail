using System.Text;
using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

public class BlazorProductsTests : BlazorTestBase
{
    public BlazorProductsTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static readonly byte[] MinimalPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    private static string Stamp() => Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task ProductList_LoadsAndSortsByPrice()
    {
        await LoginAsAdminAsync();
        await CreateStampedProductAsync("Blazor Sort", Stamp());

        await GotoAppAsync("products");
        await Page.Locator(".mud-table-body tr.mud-table-row").First.WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });

        // Sorting by a decimal column must work on SQLite too (it can't ORDER BY decimal natively).
        var reload = Page.WaitForResponseAsync(r => r.Url.Contains("/api/products?") && r.Url.Contains("sort=price"));
        await Page.Locator(".mud-table-sort-label").Filter(new LocatorFilterOptions { HasTextString = "Sale price" }).ClickAsync();
        var response = await reload;
        Assert.Equal(200, response.Status);
        await Page.Locator(".mud-table-body tr.mud-table-row").First.WaitForAsync(new LocatorWaitForOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// The full Add form: pricing auto-calc, barcode, a category's custom fields and a photo, then
    /// the details page shows all of it — and the list finds the product by its barcode.
    /// </summary>
    [Fact]
    public async Task CreateProduct_WithBarcodeCustomFieldsAndPhoto_ShowsOnDetails()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var name = $"Blazor Full {stamp}";
        var barcode = $"480{stamp}";

        await GotoAppAsync("products/new");
        await FillFieldAsync("Item name", name);
        await FillFieldAsync("SKU", $"BLZ-{stamp}");
        await FillFieldAsync("Barcode", barcode);
        await FillFieldAsync("Cost price", "10");
        await FillFieldAsync("Markup %", "50");
        await Assertions.Expect(Field("Sale price")).ToHaveValueAsync("15.00");

        await SelectOptionAsync("Category", "Baby Care");
        await FillFieldAsync("Material", "Cotton");
        await Page.Locator(".mud-switch").Filter(new LocatorFilterOptions { HasTextString = "Hypoallergenic" }).ClickAsync();

        await Page.SetInputFilesAsync("input[type=file]", new FilePayload { Name = "photo.png", MimeType = "image/png", Buffer = MinimalPng });
        await Assertions.Expect(Page.GetByText("photo.png is uploaded when you save.")).ToBeVisibleAsync();

        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create product" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });

        var content = Page.Locator("article.content");
        await Assertions.Expect(content).ToContainTextAsync(name);
        await Assertions.Expect(content).ToContainTextAsync(barcode);
        await Assertions.Expect(content).ToContainTextAsync("Baby Care");
        await Assertions.Expect(content).ToContainTextAsync("Cotton");
        await Assertions.Expect(content).ToContainTextAsync("₱15.00");

        var photo = Page.Locator($"img[alt='{name}']");
        var src = await photo.GetAttributeAsync("src");
        Assert.StartsWith("/ProductImages/", src);
        await Page.WaitForFunctionAsync(
            "() => { const i = document.querySelector(\"img[alt='QR code']\"); return !!i && i.complete && i.naturalWidth > 0; }",
            null, new PageWaitForFunctionOptions { Timeout = UiTimeoutMs });

        await GotoAppAsync("products");
        await Page.GetByLabel("Search name, SKU, barcode or category").FillAsync(barcode);
        await Assertions.Expect(Page.Locator(".mud-table-body tr.mud-table-row")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".mud-table-body tr.mud-table-row").First).ToContainTextAsync(name);
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// An edit leaves the previous custom field values behind (deactivated); the page must show the new one.
    /// </summary>
    [Fact]
    public async Task EditProduct_CustomField_KeepsTheNewValue()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        await GotoAppAsync("products/new");
        await FillFieldAsync("Item name", $"Blazor Field {stamp}");
        await FillFieldAsync("SKU", $"FLD-{stamp}");
        await FillFieldAsync("Cost price", "10");
        await SelectOptionAsync("Category", "Baby Care");
        await FillFieldAsync("Material", "Cotton");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create product" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        var details = new Uri(Page.Url).AbsolutePath.TrimStart('/');

        await GotoAppAsync($"{details}/edit");
        await Assertions.Expect(Field("Material")).ToHaveValueAsync("Cotton", new LocatorAssertionsToHaveValueOptions { Timeout = UiTimeoutMs });
        await FillFieldAsync("Material", "Bamboo");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save changes" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });

        await GotoAppAsync(details);
        var content = Page.Locator("article.content");
        await Assertions.Expect(content).ToContainTextAsync("Bamboo", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(content).Not.ToContainTextAsync("Cotton");
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// The Products search also matches the category name, starts again from page 1, and is kept in the
    /// address so opening a product and going back returns to the same results.
    /// </summary>
    [Fact]
    public async Task ProductSearch_MatchesCategory_AndSurvivesOpeningAProduct()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var name = $"Blazor Search {stamp}";
        await GotoAppAsync("products/new");
        await FillFieldAsync("Item name", name);
        await FillFieldAsync("SKU", $"SRCH-{stamp}");
        await FillFieldAsync("Cost price", "10");
        await SelectOptionAsync("Category", "Baby Care");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create product" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });

        await GotoAppAsync("products");
        var rows = Page.Locator(".mud-table-body tr.mud-table-row");
        await Page.GetByLabel("Search name, SKU, barcode or category").FillAsync("baby care");
        await Assertions.Expect(rows.Filter(new LocatorFilterOptions { HasTextString = name })).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await Page.GetByLabel("Search name, SKU, barcode or category").FillAsync($"srch-{stamp}");
        await Assertions.Expect(rows).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Page.WaitForURLAsync(new Regex(@"[?&]q=srch-"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });

        await rows.First.ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Page.GoBackAsync();
        await WaitForInteractiveAsync();
        await Assertions.Expect(Page.GetByLabel("Search name, SKU, barcode or category")).ToHaveValueAsync($"srch-{stamp}");
        await Assertions.Expect(rows).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(rows.First).ToContainTextAsync(name);

        // Phones: the same result as one card (table cells hidden), sorted with the select, tap opens the product.
        await Page.SetViewportSizeAsync(390, 844);
        var card = Page.Locator("[data-testid=product-card]");
        await Assertions.Expect(card).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(card.First).ToBeVisibleAsync();
        await Assertions.Expect(card.First).ToContainTextAsync(name);
        await Assertions.Expect(card.First).ToContainTextAsync("Baby Care");
        await Assertions.Expect(Page.Locator(".prod-col").First).ToBeHiddenAsync();
        await Page.Locator(".prod-sort-wrap .prod-sort").ClickAsync();
        await Page.Locator(".mud-popover-open .mud-list-item").Filter(new LocatorFilterOptions { HasTextString = "Lowest stock" }).First.ClickAsync();
        await Assertions.Expect(card).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await card.First.ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>"Delete" is a soft delete: switching a product off keeps it listed, as Inactive.</summary>
    [Fact]
    public async Task EditProduct_Deactivate_StaysListedAsInactive()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var name = await CreateStampedProductAsync("Blazor Edit", stamp);

        await Page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Edit" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+/edit$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await FillFieldAsync("Item name", name + " v2");
        await Page.Locator(".mud-switch").First.ClickAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save changes" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/products/\d+$"), new PageWaitForURLOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator("article.content")).ToContainTextAsync(name + " v2");
        await Assertions.Expect(Page.Locator("article.content .mud-chip").First).ToHaveTextAsync("Inactive");

        await GotoAppAsync("products");
        await Page.GetByLabel("Search name, SKU, barcode or category").FillAsync($"BLZ-{stamp}");
        var row = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = name });
        await Assertions.Expect(row).ToContainTextAsync("Inactive", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// CSV import runs on a background service with no signed-in user of its own; the imported
    /// products must still land in the uploader's tenant (they were invisible before that fix).
    /// </summary>
    [Fact]
    public async Task ImportCsv_Completes_AndProductsAreListed()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var csv = "SKU,Name,Category,Cost,Price [Main Store],In stock [Main Store]\n" +
                  $"IMP-{stamp}-1,Imported One {stamp},Imported {stamp},1.50,3.00,7\n" +
                  $"IMP-{stamp}-2,Imported Two {stamp},,2,4,0\n";

        await GotoAppAsync("products/import");
        await Page.SetInputFilesAsync("input[type=file]", new FilePayload { Name = "products.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(csv) });
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Import products" }).ClickAsync();
        var summary = Page.Locator(".mud-alert-message").Filter(new LocatorFilterOptions { HasTextString = "Created 2, updated 0, skipped 0, errors 0." });
        await Assertions.Expect(summary).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30000 });

        await GotoAppAsync("products");
        await Page.GetByLabel("Search name, SKU, barcode or category").FillAsync($"IMP-{stamp}");
        await Assertions.Expect(Page.Locator(".mud-table-body tr.mud-table-row")).ToHaveCountAsync(2, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        var first = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = $"Imported One {stamp}" });
        await Assertions.Expect(first).ToContainTextAsync("₱3.00");
        await Assertions.Expect(first).ToContainTextAsync($"Imported {stamp}");
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// Uploading a newer export inserts new items and turns each stock difference on an existing
    /// item into an adjustment, up or down, with a note saying what happened. A blank count isn't
    /// a count of zero, so it must leave stock alone.
    /// </summary>
    [Fact]
    public async Task ReimportCsv_AdjustsStockDifferences_AndInsertsNewItems()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        const string header = "Handle,SKU,Name,Category,Cost,Track stock,Price [Main Store],In stock [Main Store]\n";
        string Row(string letter, string stock) => $"h-{letter}-{stamp},RE-{stamp}-{letter},Re {letter} {stamp},,1,Y,2,{stock}\n";

        await ImportAsync(header + Row("A", "7") + Row("B", "5") + Row("C", "4"), "Created 3, updated 0, skipped 0, errors 0. Stock adjustments: 3.");
        await ImportAsync(header + Row("A", "9") + Row("B", "3") + Row("C", "") + Row("D", "6"), "Created 1, updated 2, skipped 1, errors 0. Stock adjustments: 3.");

        var report = Page.Locator("#import-report");
        await Assertions.Expect(report).ToContainTextAsync($"Removed 2 of Re B {stamp} during Loyverse import (stock went from 5 to 3)");
        await Assertions.Expect(report).ToContainTextAsync($"Opening stock of 6 Re D {stamp} from Loyverse import");
        await Assertions.Expect(report).ToContainTextAsync("No count in the file");

        // The printout opens in its own window. window.print is stubbed so it stays open to be read.
        await Page.Context.AddInitScriptAsync("window.print = () => {};");
        var printout = await Page.RunAndWaitForPopupAsync(() =>
            Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Print report" }).ClickAsync());
        await Assertions.Expect(printout.Locator("h1")).ToHaveTextAsync("Product import report");
        await Assertions.Expect(printout.Locator("tbody tr")).ToHaveCountAsync(4);
        await Assertions.Expect(printout.Locator("tbody tr").First).ToContainTextAsync($"Re B {stamp}");
        await printout.CloseAsync();

        await GotoAppAsync("adjustments");
        await Page.GetByPlaceholder("Product, SKU or note").FillAsync("during Loyverse import");
        await Page.WaitForTimeoutAsync(400);   // the page debounces the search
        var rows = Page.Locator(".mud-table-body tr.mud-table-row");
        var added = rows.Filter(new LocatorFilterOptions { HasTextString = $"Added 2 of Re A {stamp} during Loyverse import (stock went from 7 to 9)" });
        await Assertions.Expect(added).ToContainTextAsync("+2", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        var removed = rows.Filter(new LocatorFilterOptions { HasTextString = $"Removed 2 of Re B {stamp} during Loyverse import (stock went from 5 to 3)" });
        await Assertions.Expect(removed).ToContainTextAsync("−2", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        await GotoAppAsync("products");
        await Page.GetByLabel("Search name, SKU, barcode or category").FillAsync($"RE-{stamp}-C");
        var blankCount = Page.Locator(".mud-table-body tr.mud-table-row").Filter(new LocatorFilterOptions { HasTextString = $"Re C {stamp}" });
        await Assertions.Expect(blankCount).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(blankCount).ToContainTextAsync("4");
        await AssertNoBlazorErrorAsync();
    }

    private async Task ImportAsync(string csv, string expectedSummary)
    {
        await GotoAppAsync("products/import");
        await Page.SetInputFilesAsync("input[type=file]", new FilePayload { Name = "products.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(csv) });
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Import products" }).ClickAsync();
        var summary = Page.Locator(".mud-alert-message").Filter(new LocatorFilterOptions { HasTextString = expectedSummary });
        await Assertions.Expect(summary).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30000 });
    }

    private async Task<string> CreateStampedProductAsync(string prefix, string stamp)
    {
        var name = $"{prefix} {stamp}";
        await CreateProductViaFormAsync(name, $"BLZ-{stamp}");
        return name;
    }
}
