using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// Settings → Claude connection and the MCP address Claude uses with the key made there: it works as the key's owner,
/// inside their business only, stops when revoked, and a view-only key can't change anything.
/// </summary>
public class ClaudeConnectionTests : BlazorTestBase
{
    public ClaudeConnectionTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private static string Stamp() => Guid.NewGuid().ToString("N")[..8];

    private async Task<string> CreateKeyAsync(IAPIRequestContext api, bool canChange)
    {
        var response = await api.PostAsync("/api/admin/api-keys", new() { DataObject = new { name = $"Test {Stamp()}", canChange } });
        Assert.True(response.Ok, await response.TextAsync());
        return JsonDocument.Parse(await response.TextAsync()).RootElement.GetProperty("key").GetString()!;
    }

    private async Task<HttpResponseMessage> PostAsync(string? key, string method, object? parameters = null)
    {
        using var http = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters ?? new { } }) };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (key != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await http.SendAsync(request);
    }

    private async Task<JsonNode> RpcAsync(string key, string method, object? parameters = null)
    {
        var response = await PostAsync(key, method, parameters);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method}: {(int)response.StatusCode} {text}");
        var data = text.StartsWith('{') ? text : text.Split('\n').Last(l => l.StartsWith("data:") && l.Length > 6)[5..];
        var answer = JsonNode.Parse(data)!;
        Assert.True(answer["result"] != null, data);
        return answer["result"]!;
    }

    private async Task<string[]> ToolsAsync(string key) =>
        (await RpcAsync(key, "tools/list"))["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToArray();

    private async Task<(bool Ok, string Text)> CallAsync(string key, string tool, object? args = null)
    {
        var result = await RpcAsync(key, "tools/call", new { name = tool, arguments = args ?? new { } });
        return (result["isError"]?.GetValue<bool>() != true, result["content"]![0]!["text"]!.GetValue<string>());
    }

    private async Task<JsonNode> CallOkAsync(string key, string tool, object? args = null)
    {
        var (ok, text) = await CallAsync(key, tool, args);
        Assert.True(ok, $"{tool}: {text}");
        return JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task Owner_MakesKey_ClaudeUsesIt_ThenItIsRevoked()
    {
        await LoginAsAdminAsync();
        await GotoAppAsync("claude-connection");
        var name = $"My Claude {Stamp()}";
        await FillFieldAsync("Name", name);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create key" }).ClickAsync();
        var field = Page.GetByLabel("API key", new() { Exact = true });
        await Assertions.Expect(field).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^merc_.{43}$"), new() { Timeout = UiTimeoutMs });
        var key = await field.InputValueAsync();
        await Assertions.Expect(Page.GetByLabel("Address", new() { Exact = true })).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^http.*/mcp$"));

        var start = await RpcAsync(key, "initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } });
        Assert.Equal("mercurius", start["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Contains("update_product", await ToolsAsync(key));

        // The key is kept only as a hash, and never listed again.
        var listed = await (await Page.APIRequest.GetAsync("/api/admin/api-keys")).TextAsync();
        Assert.DoesNotContain(key, listed);

        await GotoAppAsync("claude-connection");
        var row = Page.GetByTestId("api-key-row").Filter(new() { HasText = name });
        await Assertions.Expect(row).ToContainTextAsync("Last used", new() { Timeout = UiTimeoutMs });
        await row.GetByRole(AriaRole.Button, new() { Name = "Revoke" }).ClickAsync();
        await Page.Locator(".mud-dialog").GetByRole(AriaRole.Button, new() { Name = "Revoke" }).ClickAsync();
        await Assertions.Expect(row).ToContainTextAsync("Revoked", new() { Timeout = UiTimeoutMs });
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(key, "tools/list")).StatusCode);
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task Address_NeedsAKey_AndAKeyOnlyWorksThere()
    {
        await LoginAsAdminAsync();
        var key = await CreateKeyAsync(Page.APIRequest, canChange: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(null, "tools/list")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync("merc_wrong", "tools/list")).StatusCode);
        // The browser's own sign-in doesn't open it either.
        Assert.Equal(401, (await Page.APIRequest.PostAsync("/mcp", new() { DataObject = new { jsonrpc = "2.0", id = 1, method = "tools/list" } })).Status);

        using var http = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        foreach (var path in new[] { "/api/products", "/api/admin/api-keys", "/api/users" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Claude_ManagesProducts_AndEveryViewToolAnswers()
    {
        await LoginAsAdminAsync();
        var key = await CreateKeyAsync(Page.APIRequest, canChange: true);
        var stamp = Stamp();

        var created = await CallOkAsync(key, "create_product", new { name = $"Claude {stamp}", productCode = $"CL-{stamp}", currentCostPrice = 10, currentSalePrice = 15, note = "keep me", lowStockCount = 5 });
        var id = created["id"]!.GetValue<int>();

        // An edit keeps what it doesn't mention.
        await CallOkAsync(key, "update_product", new { id, currentSalePrice = 17.5 });
        var product = await CallOkAsync(key, "get_product", new { id });
        Assert.Equal(17.5m, product["currentSalePrice"]!.GetValue<decimal>());
        Assert.Equal(10m, product["currentCostPrice"]!.GetValue<decimal>());
        Assert.Equal("keep me", product["note"]!.GetValue<string>());
        Assert.True(product["isActive"]!.GetValue<bool>());

        var several = await CallOkAsync(key, "update_products", new { items = new object[] { new { id, currentSalePrice = 20 }, new { id = 99999999, currentSalePrice = 1 } } });
        Assert.Equal(1, several["changed"]!.GetValue<int>());
        Assert.Equal(1, several["failed"]!.GetValue<int>());

        var (ok, text) = await CallAsync(key, "update_product", new { id, price = 5 });
        Assert.False(ok);
        Assert.Contains("Unknown argument", text);

        // Stock goes through an adjustment, and the trail says it was Claude.
        var reason = (await CallOkAsync(key, "list_adjustment_reasons")).AsArray().FirstOrDefault(r => r!["isInbound"]!.GetValue<bool>())?["id"]?.GetValue<int>();
        if (reason == null)
        {
            var made = await Page.APIRequest.PostAsync("/api/adjustment-reasons", new() { DataObject = new { name = $"Found {stamp}", isInbound = true } });
            reason = JsonDocument.Parse(await made.TextAsync()).RootElement.GetProperty("id").GetInt32();
        }
        await CallOkAsync(key, "adjust_stock", new { productId = id, reasonId = reason, quantity = 3 });
        var low = await CallOkAsync(key, "search_products", new { search = stamp, lowStock = true });
        Assert.Equal(3m, low["items"]![0]!["stock"]!.GetValue<decimal>());
        var trail = await (await Page.APIRequest.GetAsync($"/api/audit-trail?source=Claude&search={stamp}")).TextAsync();
        Assert.Contains($"Claude {stamp}", trail);

        // A purchase order from start to approval.
        var supplier = (await CallOkAsync(key, "create_supplier", new { name = $"Supplier {stamp}" }))["id"]!.GetValue<int>();
        await CallOkAsync(key, "create_purchase_order", new { supplierId = supplier, draft = false, lines = new[] { new { productId = id, quantity = 10, estimatedUnitCost = 9 } } });
        var order = (await CallOkAsync(key, "list_purchase_orders", new { search = $"Supplier {stamp}" }))["items"]![0]!["id"]!.GetValue<int>();
        await CallOkAsync(key, "approve_purchase_order", new { id = order });
        await CallOkAsync(key, "receive_shipment", new { supplierId = supplier, purchaseOrderId = order, items = new[] { new { productId = id, quantity = 10, unitCost = 9, unitSalePrice = 20 } } });
        Assert.Equal(13m, (await CallOkAsync(key, "get_product", new { id }))["currentStock"]!.GetValue<decimal>());

        // Health details never reach Claude, and an edit from there doesn't wipe them.
        var customer = await Page.APIRequest.PostAsync("/api/customers", new() { DataObject = new { firstName = "Ana", lastName = stamp, allergies = "penicillin", isActive = true } });
        var customerId = JsonDocument.Parse(await customer.TextAsync()).RootElement.GetProperty("id").GetInt32();
        await CallOkAsync(key, "update_customer", new { id = customerId, contactNumber = "0917" });
        Assert.DoesNotContain("penicillin", (await CallOkAsync(key, "get_customer", new { id = customerId })).ToJsonString());
        Assert.Contains("penicillin", await (await Page.APIRequest.GetAsync($"/api/customers/{customerId}")).TextAsync());

        var today = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
        var args = new Dictionary<string, object>
        {
            ["get_top_items"] = new { from = today, to = today, sortBy = "netSales" },
            ["get_item_sales"] = new { productId = id, from = today, to = today },
            ["get_product_history"] = new { id }, ["get_product_batches"] = new { productId = id }, ["get_product"] = new { id },
            ["get_stock_count"] = new { period = today[..7] }, ["get_purchase_order"] = new { id = order }, ["get_customer"] = new { id = customerId },
            ["get_sales_summary"] = new { period = "year" },
        };
        var tools = (await RpcAsync(key, "tools/list"))["tools"]!.AsArray();
        Assert.True(tools.Count > 50, $"Only {tools.Count} tools listed.");
        foreach (var tool in tools.Where(t => t!["annotations"]!["readOnlyHint"]!.GetValue<bool>()).Select(t => t!["name"]!.GetValue<string>()))
        {
            if (tool is "get_invoice" or "get_wholesale_order") continue; // no such record here
            await CallOkAsync(key, tool, args.GetValueOrDefault(tool));
        }
    }

    [Fact]
    public async Task ViewOnlyKey_ChangesNothing_AndAnotherBusinessSeesNothing()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var mine = await CreateKeyAsync(Page.APIRequest, canChange: true);
        var id = (await CallOkAsync(mine, "create_product", new { name = $"Private {stamp}", currentSalePrice = 5 }))["id"]!.GetValue<int>();

        var viewOnly = await CreateKeyAsync(Page.APIRequest, canChange: false);
        Assert.DoesNotContain("update_product", await ToolsAsync(viewOnly));
        Assert.False((await CallAsync(viewOnly, "update_product", new { id, currentSalePrice = 1 })).Ok);

        var email = $"claude-{stamp}@example.com";
        const string password = "Tenant@12345";
        var made = await Page.APIRequest.PostAsync("/api/platform/tenants", new() { DataObject = new { tenantName = $"Other {stamp}", firstLocationName = "Main", adminEmail = email, adminPassword = password, requirePasswordChange = false } });
        Assert.True(made.Ok, await made.TextAsync());
        var tenantId = JsonDocument.Parse(await made.TextAsync()).RootElement.GetProperty("id").GetInt32();
        await using var other = await Fixture.Browser.Browser.NewContextAsync(new() { BaseURL = BaseUrl });
        var page = await other.NewPageAsync();
        await page.GotoAsync("/account/login");
        await page.FillAsync("#email", email);
        await page.FillAsync("#password", password);
        await page.ClickAsync("#loginSubmit");
        await page.WaitForURLAsync(url => !url.Contains("/account/login"));
        var theirs = await CreateKeyAsync(other.APIRequest, canChange: true);

        Assert.Equal(0, (await CallOkAsync(theirs, "search_products", new { search = stamp }))["total"]!.GetValue<int>());
        Assert.False((await CallAsync(theirs, "get_product", new { id })).Ok);
        Assert.False((await CallAsync(theirs, "update_product", new { id, currentSalePrice = 1 })).Ok);
        Assert.Equal(5m, (await CallOkAsync(mine, "get_product", new { id }))["currentSalePrice"]!.GetValue<decimal>());
        Assert.Contains($"Other {stamp}", (await CallOkAsync(theirs, "get_business")).ToJsonString());
        // They can't see or revoke this business's keys.
        Assert.DoesNotContain(mine[^4..], await (await other.APIRequest.GetAsync("/api/admin/api-keys")).TextAsync());

        // Suspending the business stops its key.
        await Page.APIRequest.PutAsync($"/api/platform/tenants/{tenantId}/active", new() { DataObject = new { isActive = false } });
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(theirs, "tools/list")).StatusCode);
    }
}
