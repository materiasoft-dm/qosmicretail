using System.Text.Json;
using System.Text.RegularExpressions;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests;

/// <summary>
/// Receive Shipment → receipt photo, read by Claude (a fake Anthropic API, FakeAnthropicServer): the
/// matched line fills the quantity, cost, batch and expiry; a line Claude couldn't match is listed for
/// manual matching. Nothing is saved until staff press Save.
/// </summary>
public class ReceiptScanTests : BlazorTestBase
{
    public ReceiptScanTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    // A valid 1x1 PNG.
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task ReceiptPhoto_ReadByClaude_FillsMatchedLineAndListsTheRest()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var name = $"Scan item {stamp}";
        await Page.EvaluateAsync(@"async (body) => {
            const r = await fetch('/api/products', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
            if (!r.ok) throw new Error('product ' + r.status + ' ' + await r.text());
        }", new { name, productCode = $"SC-{stamp}", currentCostPrice = 10m, markUpPercentage = 50m, lowStockCount = 0m });

        var fake = Fixture.Server.FakeAnthropic;
        fake.Reply = request =>
        {
            // The catalog is sent as "id | name | code | barcode" lines: answer with this product's id.
            var id = Regex.Match(request, $@"(\d+) \| {Regex.Escape(name)} \|").Groups[1].Value;
            return JsonSerializer.Serialize(new
            {
                lines = new object[]
                {
                    new { receipt_text = $"{name} x24 @12.50", product_id = int.Parse(id), quantity = 24, unit_cost = 12.5, batch_number = "LOT-7", expiry_date = "2028-03-31" },
                    new { receipt_text = "Mystery item 5", product_id = (int?)null, quantity = 5, unit_cost = (decimal?)null, batch_number = (string?)null, expiry_date = (string?)null },
                }
            });
        };

        await GotoAppAsync("shipments");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Receive Shipment" }).ClickAsync();
        await Page.GetByLabel("Take or choose a delivery receipt photo").SetInputFilesAsync(new FilePayload
        {
            Name = "receipt.png", MimeType = "image/png", Buffer = TinyPng
        });

        await Assertions.Expect(Page.GetByText("Suggested quantities for 1 product")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".receipt-unmatched")).ToContainTextAsync("Mystery item 5");
        await Assertions.Expect(Page.Locator(".receipt-unmatched")).ToContainTextAsync("Qty 5");
        await Assertions.Expect(Page.GetByLabel("Quantity received").Last).ToHaveValueAsync("24");
        await Assertions.Expect(Page.GetByLabel("Batch number").Last).ToHaveValueAsync("LOT-7");
        await Assertions.Expect(Page.GetByLabel("Expiry date").Last).ToHaveValueAsync("2028-03-31");

        // Claude got the photo, the product list and a JSON schema to answer in, with the server's key.
        Assert.Equal(FakeAnthropicServer.ApiKey, fake.LastApiKey);
        Assert.Contains("\"image\"", fake.LastRequest);
        Assert.Contains(name, fake.LastRequest);
        Assert.Contains("json_schema", fake.LastRequest);
        Assert.Contains("claude-haiku-5-5", fake.LastRequest);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ReceiptReader_NvidiaKeyAndModelPicker_ReadsWithChosenNvidiaModel()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var name = $"Nim item {stamp}";
        await Page.EvaluateAsync(@"async (body) => {
            const r = await fetch('/api/products', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
            if (!r.ok) throw new Error('product ' + r.status + ' ' + await r.text());
        }", new { name, productCode = $"NI-{stamp}", currentCostPrice = 10m, markUpPercentage = 50m, lowStockCount = 0m });

        // Settings → Receipt reader: save an NVIDIA key (stored encrypted, never shown again).
        await GotoAppAsync("receipt-reader");
        await Assertions.Expect(Page.GetByText("Using the server's key")).ToBeVisibleAsync(); // Claude's, from config
        await Page.Locator("[data-testid='reader-key-nvidia'] input, input[data-testid='reader-key-nvidia']").First.FillAsync("nvapi-e2e-test-key-123456");
        await Page.Locator("[data-testid='reader-save-key-nvidia']").ClickAsync();
        await Assertions.Expect(Page.GetByText("Key saved", new PageGetByTextOptions { Exact = true })).ToBeVisibleAsync();

        // NIM models answer free text: fenced JSON with a model-ish preamble must still be read.
        var fake = Fixture.Server.FakeAnthropic;
        fake.Reply = request =>
        {
            var id = Regex.Match(request, $@"(\d+) \| {Regex.Escape(name)} \|").Groups[1].Value;
            return "Here are the lines:\n```json\n" + JsonSerializer.Serialize(new
            {
                lines = new object[] { new { receipt_text = $"{name} x6", product_id = id, quantity = "6", unit_cost = 11, batch_number = (string?)null, expiry_date = (string?)null } }
            }) + "\n```";
        };

        // Receive Shipment: an admin can pick a model for one photo.
        await GotoAppAsync("shipments");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Receive Shipment" }).ClickAsync();
        await Page.Locator(".receipt-reader-select").First.ClickAsync();
        await Page.Locator(".mud-popover-open .mud-list-item").Filter(new LocatorFilterOptions { HasTextString = "Nemotron 3.5 Super VL" })
            .First.ClickAsync();
        await Page.GetByLabel("Take or choose a delivery receipt photo").SetInputFilesAsync(new FilePayload
        {
            Name = "receipt.png", MimeType = "image/png", Buffer = TinyPng
        });

        await Assertions.Expect(Page.GetByText("Read by Nemotron 3.5 Super VL")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.GetByLabel("Quantity received").Last).ToHaveValueAsync("6");
        Assert.Equal("/v1/chat/completions", fake.LastPath);
        Assert.Equal("nvapi-e2e-test-key-123456", fake.LastApiKey);
        Assert.Contains("image_url", fake.LastRequest);
        Assert.Matches("data:image/(png|jpeg);base64,", fake.LastRequest); // the browser may shrink it to JPEG first
        Assert.Contains("nvidia/nemotron-3.5-super-vl-120b-a12b", fake.LastRequest);

        // Choosing a default model is saved for the business (then put back for the other tests).
        await GotoAppAsync("receipt-reader");
        await Page.GetByText("Kimi K3.1 Pro").ClickAsync();
        await Page.Locator("[data-testid='reader-save-model']").ClickAsync();
        await Assertions.Expect(Page.GetByText("Receipts will be read by Kimi K3.1 Pro")).ToBeVisibleAsync();
        var saved = await Page.EvaluateAsync<string>("async () => (await (await fetch('/api/admin/receipt-reader')).json()).model");
        Assert.Equal("nvidia:moonshotai/kimi-k3.1-pro", saved);
        await Page.EvaluateAsync(@"async () => { await fetch('/api/admin/receipt-reader/model', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ model: 'claude:claude-haiku-5-5' }) });
            await fetch('/api/admin/receipt-reader/key/nvidia', { method: 'DELETE' }); }");
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task ReceiptReader_GeminiChosenAsDefault_ReadsWithGemini()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("");
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var name = $"Gem item {stamp}";
        await Page.EvaluateAsync(@"async (body) => {
            const r = await fetch('/api/products', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
            if (!r.ok) throw new Error('product ' + r.status + ' ' + await r.text());
        }", new { name, productCode = $"GI-{stamp}", currentCostPrice = 10m, markUpPercentage = 50m, lowStockCount = 0m });

        // Settings → Receipt reader: pick Gemini (warned until a key is added), save its key, use it for the business.
        await GotoAppAsync("receipt-reader");
        await Page.GetByText("Gemini 3.8 Flash").ClickAsync();
        await Assertions.Expect(Page.GetByText("Add a Google Gemini API key below")).ToBeVisibleAsync();
        await Page.Locator("[data-testid='reader-key-gemini'] input, input[data-testid='reader-key-gemini']").First.FillAsync("AIza-e2e-gemini-key-123456");
        await Page.Locator("[data-testid='reader-save-key-gemini']").ClickAsync();
        await Assertions.Expect(Page.GetByText("Key saved", new PageGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        await Page.GetByText("Gemini 3.8 Flash").ClickAsync();
        await Page.Locator("[data-testid='reader-save-model']").ClickAsync();
        await Assertions.Expect(Page.GetByText("Receipts will be read by Gemini 3.8 Flash")).ToBeVisibleAsync();

        var fake = Fixture.Server.FakeAnthropic;
        fake.Reply = request =>
        {
            var id = Regex.Match(request, $@"(\d+) \| {Regex.Escape(name)} \|").Groups[1].Value;
            return JsonSerializer.Serialize(new
            {
                lines = new object[] { new { receipt_text = $"{name} x4", product_id = id, quantity = 4, unit_cost = 9.5, batch_number = "G1", expiry_date = "2028-01-31" } }
            });
        };

        try
        {
            await GotoAppAsync("shipments");
            await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Receive Shipment" }).ClickAsync();
            await Page.GetByLabel("Take or choose a delivery receipt photo").SetInputFilesAsync(new FilePayload
            {
                Name = "receipt.png", MimeType = "image/png", Buffer = TinyPng
            });

            await Assertions.Expect(Page.GetByText("Read by Gemini 3.8 Flash")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
            await Assertions.Expect(Page.GetByLabel("Quantity received").Last).ToHaveValueAsync("4");
            Assert.Equal("/v1beta/openai/chat/completions", fake.LastPath);
            Assert.Equal("AIza-e2e-gemini-key-123456", fake.LastApiKey);
            Assert.Contains("image_url", fake.LastRequest);
            Assert.Contains("gemini-3.8-flash", fake.LastRequest);
        }
        finally
        {
            await Page.EvaluateAsync(@"async () => { await fetch('/api/admin/receipt-reader/model', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ model: 'claude:claude-haiku-5-5' }) });
                await fetch('/api/admin/receipt-reader/key/gemini', { method: 'DELETE' }); }");
        }
        await AssertNoBlazorErrorAsync();
    }

    /// <summary>
    /// A supplier's wording the AI can't match is matched by hand once; saving the shipment remembers it for that
    /// supplier, so the next receipt matches it by itself (and the AI is shown it as an example). Settings →
    /// Receipt names lists it.
    /// </summary>
    [Fact]
    public async Task ReceiptName_MatchedByHandOnce_IsMatchedByItselfNextTime()
    {
        await LoginAsAdminAsync();
        var supplier = await CreateTestSupplierAsync("E2E Receipt Supplier");
        await GotoAppAsync("");
        var stamp = Guid.NewGuid().ToString("N")[..6];
        var name = $"Cetirizine Hydrochloride 10mg Tablet {stamp}";
        var wording = $"CETRZ HCL 10MG TAB {stamp}";
        await Page.EvaluateAsync(@"async (body) => {
            const r = await fetch('/api/products', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
            if (!r.ok) throw new Error('product ' + r.status + ' ' + await r.text());
        }", new { name, productCode = $"RN-{stamp}", currentCostPrice = 4m, markUpPercentage = 50m, lowStockCount = 0m });

        var fake = Fixture.Server.FakeAnthropic;
        fake.Reply = _ => JsonSerializer.Serialize(new
        {
            lines = new object[] { new { receipt_text = wording, product_id = (int?)null, quantity = 100, unit_cost = 4.25, batch_number = (string?)null, expiry_date = (string?)null } }
        });

        // First delivery: the line can't be matched, so staff pick the product.
        await GotoAppAsync("shipments");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Receive Shipment" }).ClickAsync();
        await SelectOptionAsync("Supplier", supplier);
        await Page.GetByLabel("Take or choose a delivery receipt photo").SetInputFilesAsync(new FilePayload { Name = "receipt.png", MimeType = "image/png", Buffer = TinyPng });
        await Assertions.Expect(Page.GetByText("Match these receipt lines (1)")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await PickAutocompleteAsync(Page.Locator(".receipt-match-product input").First, stamp, name);
        await Assertions.Expect(Page.Locator(".receipt-unmatched")).ToHaveCountAsync(0);
        await Assertions.Expect(Page.Locator(".receipt-line-source")).ToContainTextAsync(wording);
        await Assertions.Expect(Page.GetByLabel("Quantity received").Last).ToHaveValueAsync("100");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Save", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.GetByText("Shipment received: 100 units added to stock.")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });

        // Next delivery from the same supplier: the AI still can't match it, the saved name does.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Receive Shipment" }).ClickAsync();
        await SelectOptionAsync("Supplier", supplier);
        await Page.GetByLabel("Take or choose a delivery receipt photo").SetInputFilesAsync(new FilePayload { Name = "receipt.png", MimeType = "image/png", Buffer = TinyPng });
        await Assertions.Expect(Page.GetByText("1 matched from saved receipt names")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(Page.Locator(".receipt-line-source")).ToContainTextAsync("Saved name");
        await Assertions.Expect(Page.Locator(".receipt-unmatched")).ToHaveCountAsync(0);
        Assert.Contains("Earlier receipts from this supplier", fake.LastRequest);
        Assert.Contains(wording, fake.LastRequest);

        // "Wrong item?" sends the line back to be matched by hand.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Wrong item?" }).ClickAsync();
        await Assertions.Expect(Page.GetByText("Match these receipt lines (1)")).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Cancel", Exact = true }).ClickAsync();

        // Settings → Receipt names lists it, for that supplier.
        await GotoAppAsync("receipt-names");
        var row = Page.Locator(".receipt-name-row").Filter(new LocatorFilterOptions { HasTextString = wording });
        await Assertions.Expect(row).ToContainTextAsync(name, new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await Assertions.Expect(row).ToContainTextAsync(supplier);
        await Assertions.Expect(row).ToContainTextAsync("Confirmed 1×");

        // Searching by the abbreviation's full word finds it too.
        await Page.GetByLabel("Search").FillAsync($"cetrz hydrochloride 10 mg tablet {stamp}");
        await Assertions.Expect(Page.Locator(".receipt-name-row")).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        // Removing it means the reader no longer uses it.
        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"Remove {wording}" }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Remove", Exact = true }).ClickAsync();
        await Assertions.Expect(Page.GetByText("Receipt name removed.")).ToBeVisibleAsync();
        await Assertions.Expect(Page.Locator(".receipt-name-row")).ToHaveCountAsync(0);
        await AssertNoBlazorErrorAsync();
    }
}
