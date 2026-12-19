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
        await Assertions.Expect(Page.GetByText("These receipt lines need manual matching")).ToContainTextAsync("Mystery item 5");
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
}
