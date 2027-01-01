using System.Text;
using System.Text.Json;
using Mercurius.E2ETests.Infrastructure;
using Microsoft.Playwright;
using Xunit;

namespace Mercurius.E2ETests.Tests.Blazor;

/// <summary>
/// Several businesses (tenants) on one system. The seeded admin's business ("A") and a business
/// created through Platform Admin ("B") must never see or change each other's data: lists, records
/// by id, writes that name the other business's ids, branches, photos, imports, job progress, the
/// audit trail, and two Loyverse shops whose receipt numbers are the same. Suspending a business
/// locks its staff out (sign-in and app tokens) without touching its data, and the platform
/// admin's own business can't be suspended. A new business's admin can be asked to choose their own
/// password. Everything runs against the throwaway test database.
/// </summary>
public class MultiTenancyTests : BlazorTestBase
{
    public MultiTenancyTests(MercuriusCollectionFixture fixture) : base(fixture) { }

    private const string TenantPassword = "Tenant@12345";


    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    private static async Task<JsonElement> JsonOf(IAPIResponse response)
    {
        Assert.True(response.Ok, $"{response.Url} answered {response.Status}: {await response.TextAsync()}");
        return Json(await response.TextAsync());
    }

    /// <summary>A separate browser session signed in as the given user.</summary>
    private async Task<IBrowserContext> SignedInContextAsync(string email, string password)
    {
        var context = await Fixture.Browser.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = BaseUrl, IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        await page.GotoAsync(LoginPath);
        await page.FillAsync("#email", email);
        await page.FillAsync("#password", password);
        await page.ClickAsync("#loginSubmit");
        await page.WaitForURLAsync(url => !url.Contains(LoginPath), new PageWaitForURLOptions { Timeout = 30000 });
        return context;
    }

    private Task<IBrowserContext> AdminContextAsync() => SignedInContextAsync(TestServerFixture.AdminEmail, TestServerFixture.AdminPassword);

    /// <summary>Creates business B through the platform admin API and returns its id and admin email.</summary>
    private static async Task<(int Id, string Email, string Name)> CreateTenantAsync(IBrowserContext platformAdmin, bool requirePasswordChange = false)
    {
        var stamp = Stamp();
        var email = $"mt-{stamp}@example.com";
        var name = $"MT Pharmacy {stamp}";
        var created = await JsonOf(await platformAdmin.APIRequest.PostAsync("/api/platform/tenants", new APIRequestContextOptions
        {
            DataObject = new
            {
                tenantName = name, businessType = "pharmacy", firstLocationName = $"MT Branch {stamp}", adminEmail = email, adminPassword = TenantPassword,
                requirePasswordChange
            }
        }));
        return (created.GetProperty("id").GetInt32(), email, name);
    }

    private static async Task<int> CreateProductAsync(IBrowserContext ctx, string name, string sku, decimal price = 20m)
    {
        var json = await JsonOf(await ctx.APIRequest.PostAsync("/api/products", new APIRequestContextOptions
        {
            DataObject = new { productCode = sku, name, currentCostPrice = price / 2, markUpPercentage = 100m, currentSalePrice = price, lowStockCount = 0m }
        }));
        return json.GetProperty("id").GetInt32();
    }

    private static async Task<(int Id, string Number)> SellAsync(IBrowserContext ctx, int productId, int customerId = 0)
    {
        var json = await JsonOf(await ctx.APIRequest.PostAsync("/api/sales/checkout", new APIRequestContextOptions
        {
            DataObject = new
            {
                syncId = Guid.NewGuid(), customerId, paymentMethod = "Cash", amountReceived = 100000m,
                items = new[] { new { productId, quantity = 1 } }
            }
        }));
        return (json.GetProperty("invoiceId").GetInt32(), json.GetProperty("invoiceNumber").GetString()!);
    }

    private static async Task<List<JsonElement>> ItemsAsync(IBrowserContext ctx, string url) =>
        (await JsonOf(await ctx.APIRequest.GetAsync(url))).GetProperty("items").EnumerateArray().ToList();

    private static async Task<List<int>> BranchIdsAsync(IBrowserContext ctx) =>
        (await ItemsAsync(ctx, "/api/locations")).Select(l => l.GetProperty("id").GetInt32()).ToList();

    [Fact]
    public async Task TwoBusinesses_CantSeeEachOthersData()
    {
        var a = await AdminContextAsync();
        var (_, bEmail, _) = await CreateTenantAsync(a);
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            var stamp = Stamp();
            var aProduct = await CreateProductAsync(a, $"MT-A Paracetamol {stamp}", $"MTA-{stamp}");
            var aCustomer = (await JsonOf(await a.APIRequest.PostAsync("/api/customers", new APIRequestContextOptions
            {
                DataObject = new { firstName = "Alma", lastName = $"MTA{stamp}" }
            }))).GetProperty("id").GetInt32();
            var aSupplier = (await JsonOf(await a.APIRequest.PostAsync("/api/suppliers", new APIRequestContextOptions
            {
                DataObject = new { name = $"MT-A Supplier {stamp}" }
            }))).GetProperty("id").GetInt32();
            var (aInvoice, aNumber) = await SellAsync(a, aProduct, aCustomer);
            var aShipment = (await JsonOf(await a.APIRequest.PostAsync("/api/shipments", new APIRequestContextOptions
            {
                DataObject = new { syncId = Guid.NewGuid(), statusId = 1, supplierId = aSupplier }
            }))).GetProperty("id").GetInt32();

            // B's lists: none of A's records, whatever the search.
            Assert.Empty(await ItemsAsync(b, $"/api/products?search=MTA-{stamp}"));
            Assert.Empty(await ItemsAsync(b, $"/api/customers?search=MTA{stamp}"));
            Assert.Empty(await ItemsAsync(b, $"/api/suppliers?search=MT-A Supplier {stamp}"));
            Assert.Empty(await ItemsAsync(b, $"/api/invoice-list?search={aNumber}"));
            Assert.DoesNotContain((await BranchIdsAsync(a))[0], await BranchIdsAsync(b));

            // A's records by id: not found for B.
            Assert.Equal(404, (await b.APIRequest.GetAsync($"/api/products/{aProduct}")).Status);
            Assert.Equal(404, (await b.APIRequest.GetAsync($"/api/customers/{aCustomer}")).Status);
            Assert.Equal(404, (await b.APIRequest.GetAsync($"/api/invoice-list/{aInvoice}")).Status);
            Assert.Equal(404, (await b.APIRequest.GetAsync($"/api/products/{aProduct}/qrcode")).Status);
            Assert.Equal(404, (await b.APIRequest.GetAsync($"/api/shipments/{aShipment}")).Status);
            var history = await b.APIRequest.GetAsync($"/api/products/{aProduct}/history");
            Assert.True(history.Status is 404 or 200, $"history answered {history.Status}");
            if (history.Status == 200) Assert.DoesNotContain(aNumber, await history.TextAsync());

            // The till catalog, the dashboard and the reports don't carry A's product or sale.
            Assert.DoesNotContain($"MTA-{stamp}", await (await b.APIRequest.GetAsync("/api/sales/offline-catalog")).TextAsync());
            Assert.DoesNotContain($"MTA-{stamp}", await (await b.APIRequest.GetAsync("/api/reports/supplier-prices?months=0")).TextAsync());
            Assert.DoesNotContain($"MT-A Paracetamol {stamp}", await (await b.APIRequest.GetAsync("/api/sales/customers")).TextAsync());

            // B's audit trail has none of A's activity, and B's users list has none of A's users.
            Assert.DoesNotContain($"MTA-{stamp}", await (await b.APIRequest.GetAsync($"/api/audit-trail?search=MTA-{stamp}")).TextAsync());
            Assert.DoesNotContain(TestServerFixture.AdminEmail, await (await b.APIRequest.GetAsync("/api/users")).TextAsync());

            // The same SKU can exist in both businesses: they are separate catalogs.
            var bSameSku = await CreateProductAsync(b, $"MT-B Paracetamol {stamp}", $"MTA-{stamp}");
            Assert.NotEqual(aProduct, bSameSku);
            Assert.Single(await ItemsAsync(a, $"/api/products?search=MTA-{stamp}"));
            Assert.Single(await ItemsAsync(b, $"/api/products?search=MTA-{stamp}"));

            // And through the UI: B's Products page doesn't show A's product.
            var bPage = await b.NewPageAsync();
            await bPage.GotoAsync("/products");
            await bPage.Locator(".page[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions { Timeout = BootTimeoutMs });
            await Assertions.Expect(bPage.Locator("article.content")).ToContainTextAsync($"MT-B Paracetamol {stamp}", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
            await Assertions.Expect(bPage.Locator("article.content")).Not.ToContainTextAsync($"MT-A Paracetamol {stamp}");
        }
        finally
        {
            await a.CloseAsync();
            await b.CloseAsync();
        }
    }

    [Fact]
    public async Task Business_CantChangeOrLinkToAnotherBusinessesRecords()
    {
        var a = await AdminContextAsync();
        var (_, bEmail, _) = await CreateTenantAsync(a);
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            var stamp = Stamp();
            var aProduct = await CreateProductAsync(a, $"MT-A Amoxicillin {stamp}", $"MTX-{stamp}");
            var aSupplier = (await JsonOf(await a.APIRequest.PostAsync("/api/suppliers", new APIRequestContextOptions
            {
                DataObject = new { name = $"MT-A Supplier {stamp}" }
            }))).GetProperty("id").GetInt32();
            var aCustomer = (await JsonOf(await a.APIRequest.PostAsync("/api/customers", new APIRequestContextOptions
            {
                DataObject = new { firstName = "Ben", lastName = $"MTX{stamp}" }
            }))).GetProperty("id").GetInt32();
            var aReason = (await JsonOf(await a.APIRequest.PostAsync("/api/adjustment-reasons", new APIRequestContextOptions
            {
                DataObject = new { name = $"MT-A Reason {stamp}", isInbound = true }
            }))).GetProperty("id").GetInt32();
            var aBranch = (await BranchIdsAsync(a))[0];
            var bProduct = await CreateProductAsync(b, $"MT-B Item {stamp}", $"MTB-{stamp}");

            // Editing A's product from B: not found, and A's product is unchanged.
            var edit = await b.APIRequest.PutAsync($"/api/products/{aProduct}", new APIRequestContextOptions
            {
                DataObject = new { productCode = $"MTX-{stamp}", name = "Hijacked", currentCostPrice = 1m, markUpPercentage = 0m, currentSalePrice = 1m, lowStockCount = 0m, isActive = true }
            });
            Assert.Equal(404, edit.Status);
            Assert.Equal($"MT-A Amoxicillin {stamp}", (await JsonOf(await a.APIRequest.GetAsync($"/api/products/{aProduct}"))).GetProperty("name").GetString());

            // Selling A's product from B's till: refused, nothing saved, A's stock untouched.
            var aStockBefore = (await JsonOf(await a.APIRequest.GetAsync($"/api/products/{aProduct}"))).GetProperty("currentStock").GetDecimal();
            var sale = await b.APIRequest.PostAsync("/api/sales/checkout", new APIRequestContextOptions
            {
                DataObject = new { syncId = Guid.NewGuid(), customerId = 0, paymentMethod = "Cash", amountReceived = 1000m, items = new[] { new { productId = aProduct, quantity = 1 } } }
            });
            Assert.True(sale.Status is >= 400 and < 500, $"selling another business's product answered {sale.Status}");
            Assert.Equal(aStockBefore, (await JsonOf(await a.APIRequest.GetAsync($"/api/products/{aProduct}"))).GetProperty("currentStock").GetDecimal());

            // A sale of B's own product naming A's customer: the customer isn't found.
            var withACustomer = await b.APIRequest.PostAsync("/api/sales/checkout", new APIRequestContextOptions
            {
                DataObject = new { syncId = Guid.NewGuid(), customerId = aCustomer, paymentMethod = "Cash", amountReceived = 1000m, items = new[] { new { productId = bProduct, quantity = 1 } } }
            });
            Assert.Equal(400, withACustomer.Status);
            Assert.Contains("customer not found", await withACustomer.TextAsync());

            // A stock adjustment on A's product, or with A's reason: refused.
            var adjust = await b.APIRequest.PostAsync("/api/adjustments", new APIRequestContextOptions
            {
                DataObject = new { productId = aProduct, reasonId = aReason, quantity = 5m, note = "cross-tenant" }
            });
            Assert.True(adjust.Status is >= 400 and < 500, $"adjusting another business's product answered {adjust.Status}");
            var adjustReason = await b.APIRequest.PostAsync("/api/adjustments", new APIRequestContextOptions
            {
                DataObject = new { productId = bProduct, reasonId = aReason, quantity = 5m, note = "cross-tenant reason" }
            });
            Assert.True(adjustReason.Status is >= 400 and < 500, $"using another business's reason answered {adjustReason.Status}");

            // A purchase order to A's supplier, or for A's product: refused.
            var poSupplier = await b.APIRequest.PostAsync("/api/purchase-orders", new APIRequestContextOptions
            {
                DataObject = new { supplierId = aSupplier, lines = new[] { new { productId = bProduct, quantity = 1m, estimatedUnitCost = 1m } } }
            });
            Assert.Equal(400, poSupplier.Status);
            var bSupplier = (await JsonOf(await b.APIRequest.PostAsync("/api/suppliers", new APIRequestContextOptions
            {
                DataObject = new { name = $"MT-B Supplier {stamp}" }
            }))).GetProperty("id").GetInt32();
            var poProduct = await b.APIRequest.PostAsync("/api/purchase-orders", new APIRequestContextOptions
            {
                DataObject = new { supplierId = bSupplier, lines = new[] { new { productId = aProduct, quantity = 1m, estimatedUnitCost = 1m } } }
            });
            Assert.Equal(400, poProduct.Status);

            // A batch on A's product: not found.
            var batch = await b.APIRequest.PostAsync("/api/medicine-batches", new APIRequestContextOptions
            {
                DataObject = new { productId = aProduct, batchNumber = "X", quantity = 5m, unitCost = 1m, unitSalePrice = 2m, expiryDate = DateTime.UtcNow.AddYears(1) }
            });
            Assert.True(batch.Status is >= 400 and < 500, $"a batch on another business's product answered {batch.Status}");

            // B's product can't be put in A's category (the save is refused as a cross-business link).
            var aCategory = (await JsonOf(await a.APIRequest.GetAsync("/api/products/categories"))).EnumerateArray().First().GetProperty("id").GetInt32();
            var crossCategory = await b.APIRequest.PostAsync("/api/products", new APIRequestContextOptions
            {
                DataObject = new { productCode = $"MTC-{stamp}", name = "Cross category", productCategoryId = aCategory, currentCostPrice = 1m, markUpPercentage = 0m, currentSalePrice = 1m, lowStockCount = 0m }
            });
            Assert.Equal(400, crossCategory.Status);
            Assert.Empty(await ItemsAsync(b, $"/api/products?search=MTC-{stamp}"));

            // Switching to A's branch: refused.
            var switchBranch = await b.APIRequest.PostAsync("/api/account/branch", new APIRequestContextOptions { DataObject = new { locationId = aBranch } });
            Assert.Equal(403, switchBranch.Status);

            // Refunding A's sale from B: not found.
            var (aInvoice, _) = await SellAsync(a, aProduct);
            var refund = await b.APIRequest.PostAsync($"/api/invoice-list/{aInvoice}/refund-all", new APIRequestContextOptions
            {
                DataObject = new { reasonId = 1, restock = true, lines = Array.Empty<object>() }
            });
            Assert.True(refund.Status is 400 or 404, $"refunding another business's sale answered {refund.Status}");
            Assert.NotEqual("Refunded", (await JsonOf(await a.APIRequest.GetAsync($"/api/invoice-list/{aInvoice}"))).GetProperty("statusName").GetString());
        }
        finally
        {
            await a.CloseAsync();
            await b.CloseAsync();
        }
    }

    [Fact]
    public async Task Business_WithSeveralBranches_SalesGoToItsOwnBranch()
    {
        var a = await AdminContextAsync();
        var (_, bEmail, _) = await CreateTenantAsync(a);
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            var stamp = Stamp();
            var second = await JsonOf(await b.APIRequest.PostAsync("/api/locations", new APIRequestContextOptions
            {
                DataObject = new { name = $"MT Second Branch {stamp}" }
            }));
            var secondId = second.GetProperty("id").GetInt32();
            var bBranches = await BranchIdsAsync(b);
            Assert.Equal(2, bBranches.Count);
            Assert.DoesNotContain(secondId, await BranchIdsAsync(a));

            Assert.True((await b.APIRequest.PostAsync("/api/account/branch", new APIRequestContextOptions { DataObject = new { locationId = secondId } })).Ok);
            var me = await JsonOf(await b.APIRequest.GetAsync("/api/account/me"));
            Assert.Contains($"MT Second Branch {stamp}", me.ToString());

            var product = await CreateProductAsync(b, $"MT-B Branch Item {stamp}", $"MTBR-{stamp}");
            var (invoiceId, _) = await SellAsync(b, product);
            var invoice = await JsonOf(await b.APIRequest.GetAsync($"/api/invoice-list/{invoiceId}"));
            Assert.Contains($"MT Second Branch {stamp}", invoice.ToString());
        }
        finally
        {
            await a.CloseAsync();
            await b.CloseAsync();
        }
    }

    [Fact]
    public async Task TwoLoyverseShops_WithTheSameReceiptNumbers_BothImport()
    {
        // The fake Loyverse serves one shop; connecting it to two businesses gives both the same
        // receipt numbers (LV-...), variant ids and line ids, which used to be unique system-wide.
        // Two new businesses, so the seeded one's own Loyverse test starts from nothing.
        Fixture.Server.FakeLoyverse.Reset();
        var admin = await AdminContextAsync();
        var (_, aEmail, _) = await CreateTenantAsync(admin);
        var (_, bEmail, _) = await CreateTenantAsync(admin);
        await admin.CloseAsync();
        var a = await SignedInContextAsync(aEmail, TenantPassword);
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            foreach (var ctx in new[] { a, b })
            {
                Assert.True((await ctx.APIRequest.PutAsync("/api/admin/loyverse/token", new APIRequestContextOptions
                {
                    DataObject = new { token = FakeLoyverseServer.Token }
                })).Ok);
                var start = await ctx.APIRequest.PostAsync("/api/admin/loyverse/sync", new APIRequestContextOptions
                {
                    DataObject = new { updateStock = true, importSales = true, utcOffsetMinutes = 480 }
                });
                Assert.True(start.Status is 202 or 409, $"starting the sync answered {start.Status}");
                await WaitForSyncAsync(ctx);
            }

            var aSales = await ItemsAsync(a, "/api/invoice-list?search=LV-&pageSize=100&fromDate=2000-01-01&toDate=2100-01-01");
            var bSales = await ItemsAsync(b, "/api/invoice-list?search=LV-&pageSize=100&fromDate=2000-01-01&toDate=2100-01-01");
            Assert.NotEmpty(bSales);
            var aNumbers = aSales.Select(i => i.GetProperty("invoiceNumber").GetString()).ToHashSet();
            var bNumbers = bSales.Select(i => i.GetProperty("invoiceNumber").GetString()).ToHashSet();
            Assert.True(bNumbers.IsSubsetOf(aNumbers), "both businesses hold the same Loyverse receipt numbers");
            // Each business has its own copy (different ids), never the other's row.
            var aIds = aSales.Select(i => i.GetProperty("id").GetInt32()).ToHashSet();
            Assert.DoesNotContain(bSales, i => aIds.Contains(i.GetProperty("id").GetInt32()));

            var bProducts = await ItemsAsync(b, "/api/products?search=Loy&pageSize=50");
            Assert.Contains(bProducts, p => p.GetProperty("name").GetString() == "Loy Aspirin 500mg");
            var aProducts = await ItemsAsync(a, "/api/products?search=Loy&pageSize=50");
            Assert.DoesNotContain(bProducts, p => aProducts.Any(x => x.GetProperty("id").GetInt32() == p.GetProperty("id").GetInt32()));

            // Everything B imported landed in B's own branch.
            var bBranch = (await ItemsAsync(b, "/api/locations"))[0].GetProperty("name").GetString()!;
            var bInvoice = await JsonOf(await b.APIRequest.GetAsync($"/api/invoice-list/{bSales[0].GetProperty("id").GetInt32()}"));
            Assert.Contains(bBranch, bInvoice.ToString());

            // Running B's sync again doesn't double anything.
            await b.APIRequest.PostAsync("/api/admin/loyverse/sync", new APIRequestContextOptions { DataObject = new { updateStock = true, importSales = true, utcOffsetMinutes = 480 } });
            await WaitForSyncAsync(b);
            Assert.Equal(bSales.Count, (await ItemsAsync(b, "/api/invoice-list?search=LV-&pageSize=100&fromDate=2000-01-01&toDate=2100-01-01")).Count);

            // A's sync status and token aren't B's business: B sees its own state only.
            var bStatus = await (await b.APIRequest.GetAsync("/api/admin/loyverse/settings")).TextAsync();
            Assert.DoesNotContain(FakeLoyverseServer.Token, bStatus);
        }
        finally
        {
            // Or it would go on by itself during later tests.
            foreach (var ctx in new[] { a, b })
            {
                await ctx.APIRequest.DeleteAsync("/api/admin/loyverse/token");
                await ctx.CloseAsync();
            }
        }
    }

    private static async Task WaitForSyncAsync(IBrowserContext ctx)
    {
        for (var i = 0; i < 120; i++)
        {
            var status = Json(await (await ctx.APIRequest.GetAsync("/api/admin/loyverse/status")).TextAsync());
            var state = status.TryGetProperty("state", out var s) ? s.GetString() : status.TryGetProperty("status", out var s2) ? s2.GetString() : null;
            var running = status.TryGetProperty("running", out var r) && r.ValueKind == JsonValueKind.True;
            if (!running && state is not ("Queued" or "Running"))
            {
                Assert.DoesNotContain("Failed", state ?? "");
                return;
            }
            await Task.Delay(500);
        }
        throw new TimeoutException("The Loyverse sync didn't finish.");
    }

    [Fact]
    public async Task ProductPhotos_AreKeptAndServedPerBusiness()
    {
        var a = await AdminContextAsync();
        var (bId, bEmail, _) = await CreateTenantAsync(a);
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            var stamp = Stamp();
            var bProduct = await CreateProductAsync(b, $"MT-B Photo {stamp}", $"MTP-{stamp}");
            // A 1x1 PNG.
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
            var upload = await JsonOf(await b.APIRequest.PostAsync($"/api/products/{bProduct}/photo", new APIRequestContextOptions
            {
                Multipart = b.APIRequest.CreateFormData().Set("file", new FilePayload { Name = "photo.png", MimeType = "image/png", Buffer = png })
            }));
            var url = upload.GetProperty("imageUrl").GetString()!;
            Assert.StartsWith($"/ProductImages/{bId}/", url);
            Assert.Equal(url, (await JsonOf(await b.APIRequest.GetAsync($"/api/products/{bProduct}"))).GetProperty("imageUrl").GetString());

            // B's own users get it; A doesn't, even with the exact URL; nor does someone signed out.
            var mine = await b.APIRequest.GetAsync(url);
            Assert.Equal(200, mine.Status);
            Assert.Equal(png, await mine.BodyAsync());
            Assert.Equal(404, (await a.APIRequest.GetAsync(url)).Status);
            var anonymous = await Fixture.Browser.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = BaseUrl });
            try
            {
                var signedOut = await anonymous.APIRequest.GetAsync(url, new APIRequestContextOptions { MaxRedirects = 0 });
                Assert.NotEqual(200, signedOut.Status);
            }
            finally { await anonymous.CloseAsync(); }

            // Asking for it under A's folder, or with a path trick, finds nothing.
            var fileName = url.Split('/').Last();
            var aId = (await JsonOf(await a.APIRequest.GetAsync("/api/account/me"))).GetProperty("tenantId").GetInt32();
            Assert.Equal(404, (await a.APIRequest.GetAsync($"/ProductImages/{aId}/{fileName}")).Status);
            Assert.NotEqual(200, (await b.APIRequest.GetAsync($"/ProductImages/{bId}/..%2F{aId}%2F{fileName}")).Status);
            // Not served from the old public folder either.
            Assert.NotEqual(200, (await b.APIRequest.GetAsync($"/ProductImages/{fileName}")).Status);
        }
        finally
        {
            await a.CloseAsync();
            await b.CloseAsync();
        }
    }

    [Fact]
    public async Task CsvImport_LandsInTheImportersBusiness_AndItsProgressIsPrivate()
    {
        var a = await AdminContextAsync();
        var (_, bEmail, _) = await CreateTenantAsync(a);
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            var stamp = Stamp();
            var csv = $"SKU,Name,Category,Cost,Price,Stock\nMTI-{stamp}-1,MT Import One {stamp},MT Cat {stamp},5,10,7\nMTI-{stamp}-2,MT Import Two {stamp},MT Cat {stamp},6,12,3\n";
            var started = await JsonOf(await b.APIRequest.PostAsync("/api/products/import", new APIRequestContextOptions
            {
                Multipart = b.APIRequest.CreateFormData()
                    .Set("csvFile", new FilePayload { Name = "mt.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(csv) })
                    .Set("updateExisting", "false")
            }));
            var jobId = started.GetProperty("jobId").GetString()!;

            // A can't follow B's import, even with its job id.
            Assert.Equal(404, (await a.APIRequest.GetAsync($"/api/products/import/{jobId}")).Status);

            string status = "";
            for (var i = 0; i < 60 && status is not ("Completed" or "Failed"); i++)
            {
                await Task.Delay(500);
                status = (await JsonOf(await b.APIRequest.GetAsync($"/api/products/import/{jobId}"))).GetProperty("status").GetString()!;
            }
            Assert.Equal("Completed", status);
            Assert.Equal(404, (await a.APIRequest.GetAsync($"/api/products/import/{jobId}/report")).Status);

            Assert.Equal(2, (await ItemsAsync(b, $"/api/products?search=MTI-{stamp}")).Count);
            Assert.Empty(await ItemsAsync(a, $"/api/products?search=MTI-{stamp}"));
            // Its new category is B's alone.
            Assert.Contains($"MT Cat {stamp}", await (await b.APIRequest.GetAsync("/api/products/categories")).TextAsync());
            Assert.DoesNotContain($"MT Cat {stamp}", await (await a.APIRequest.GetAsync("/api/products/categories")).TextAsync());
            // The opening stock was recorded in B's own branch.
            var bBranch = (await ItemsAsync(b, "/api/locations"))[0].GetProperty("name").GetString()!;
            Assert.Contains(bBranch, await (await b.APIRequest.GetAsync($"/api/adjustments?search=MTI-{stamp}")).TextAsync());
            Assert.DoesNotContain($"MTI-{stamp}", await (await a.APIRequest.GetAsync($"/api/adjustments?search=MTI-{stamp}")).TextAsync());
        }
        finally
        {
            await a.CloseAsync();
            await b.CloseAsync();
        }
    }

    [Fact]
    public async Task SuspendingABusiness_LocksOutItsStaff_UntilReactivated()
    {
        await LoginAsAdminAsync();
        var (bId, bEmail, bName) = await CreateTenantAsync(Context);
        var stamp = Stamp();

        // B is working: a product, and an app token from before the suspension.
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        await CreateProductAsync(b, $"MT-S Kept {stamp}", $"MTS-{stamp}");
        await b.CloseAsync();
        using var http = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        var login = await http.PostAsync("api/auth/login", JsonBody(new { email = bEmail, password = TenantPassword }));
        Assert.True(login.IsSuccessStatusCode);
        var token = Json(await login.Content.ReadAsStringAsync()).GetProperty("token").GetString();

        // Suspend through the Tenants page: the dialog asks first, then shows Suspended.
        await GotoAppAsync("platform-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = bName }).ClickAsync();
        var dialog = Page.Locator(".mud-dialog").First;
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Suspend" }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Suspend", Exact = true }).Last.ClickAsync();
        await Assertions.Expect(Page.Locator("#tenantSuspendedNote")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = UiTimeoutMs });
        await dialog.Locator(".mud-dialog-actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true }).ClickAsync();
        await Assertions.Expect(Rows.Filter(new LocatorFilterOptions { HasTextString = bName })).ToContainTextAsync("Suspended", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });

        // Web sign-in: refused with the reason (only after the right password).
        var webCtx = await Fixture.Browser.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = BaseUrl });
        var web = await webCtx.NewPageAsync();
        await web.GotoAsync(LoginPath);
        await web.FillAsync("#email", bEmail);
        await web.FillAsync("#password", TenantPassword);
        await web.ClickAsync("#loginSubmit");
        await Assertions.Expect(web.Locator("body")).ToContainTextAsync("suspended", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        Assert.Contains(LoginPath, web.Url);
        // A wrong password still just says the credentials are wrong (no hint the business exists).
        await web.FillAsync("#email", bEmail);
        await web.FillAsync("#password", "Wrong@12345");
        await web.ClickAsync("#loginSubmit");
        await Assertions.Expect(web.Locator("body")).Not.ToContainTextAsync("suspended", new LocatorAssertionsToContainTextOptions { Timeout = UiTimeoutMs });
        await webCtx.CloseAsync();

        // App sign-in refused, and the token from before no longer works.
        var appLogin = await http.PostAsync("api/auth/login", JsonBody(new { email = bEmail, password = TenantPassword }));
        Assert.False(appLogin.IsSuccessStatusCode);
        Assert.Contains("suspended", await appLogin.Content.ReadAsStringAsync());
        var withToken = new HttpRequestMessage(HttpMethod.Get, "api/products");
        withToken.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.SendAsync(withToken)).StatusCode);

        // The platform admin's own business can't be suspended.
        var me = await JsonOf(await Context.APIRequest.GetAsync("/api/account/me"));
        var own = await Context.APIRequest.PutAsync($"/api/platform/tenants/{me.GetProperty("tenantId").GetInt32()}/active", new APIRequestContextOptions { DataObject = new { isActive = false } });
        Assert.Equal(400, own.Status);
        // Nor can a business that doesn't exist.
        Assert.Equal(404, (await Context.APIRequest.PutAsync("/api/platform/tenants/999999/active", new APIRequestContextOptions { DataObject = new { isActive = false } })).Status);

        // Reactivate: B signs in again and its data is all still there.
        var reactivated = await JsonOf(await Context.APIRequest.PutAsync($"/api/platform/tenants/{bId}/active", new APIRequestContextOptions { DataObject = new { isActive = true } }));
        Assert.True(reactivated.GetProperty("isActive").GetBoolean());
        var back = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            Assert.Single(await ItemsAsync(back, $"/api/products?search=MTS-{stamp}"));
        }
        finally { await back.CloseAsync(); }
        await AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task TenantAdmin_CantManageBusinesses()
    {
        var a = await AdminContextAsync();
        var (bId, bEmail, _) = await CreateTenantAsync(a);
        var b = await SignedInContextAsync(bEmail, TenantPassword);
        try
        {
            Assert.True((await b.APIRequest.GetAsync("/api/platform/tenants")).Status is 401 or 403);
            Assert.True((await b.APIRequest.PostAsync("/api/platform/tenants", new APIRequestContextOptions
            {
                DataObject = new { tenantName = "Nope", businessType = "pharmacy", firstLocationName = "Nope", adminEmail = $"nope-{Stamp()}@example.com", adminPassword = TenantPassword }
            })).Status is 401 or 403);
            var aId = (await JsonOf(await a.APIRequest.GetAsync("/api/account/me"))).GetProperty("tenantId").GetInt32();
            Assert.True((await b.APIRequest.PutAsync($"/api/platform/tenants/{aId}/active", new APIRequestContextOptions { DataObject = new { isActive = false } })).Status is 401 or 403);
            Assert.True((await b.APIRequest.PutAsync($"/api/platform/tenants/{bId}", new APIRequestContextOptions { DataObject = new { name = "Renamed" } })).Status is 401 or 403);
        }
        finally
        {
            await a.CloseAsync();
            await b.CloseAsync();
        }
    }

    [Fact]
    public async Task NewBusinessAdmin_CanBeAskedToChooseTheirOwnPassword()
    {
        await LoginAsAdminAsync();
        var stamp = Stamp();
        var email = $"mt-pw-{stamp}@example.com";

        // Through the Tenants page, where the box is ticked by default.
        await GotoAppAsync("platform-admin");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New tenant" }).ClickAsync();
        await Assertions.Expect(Page.GetByLabel("Ask them to choose their own password the first time they sign in")).ToBeCheckedAsync();
        await FillFieldAsync("Business name", $"MT PW Pharmacy {stamp}");
        await SelectOptionAsync("Business type", "Pharmacy");
        await FillFieldAsync("First branch", $"MT PW Branch {stamp}");
        await FillFieldAsync("Email (sign-in)", email);
        await FillFieldAsync("Password", TenantPassword);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Create tenant" }).ClickAsync();
        await Assertions.Expect(Rows.Filter(new LocatorFilterOptions { HasTextString = $"MT PW Pharmacy {stamp}" })).ToHaveCountAsync(1, new LocatorAssertionsToHaveCountOptions { Timeout = UiTimeoutMs });

        await Context.ClearCookiesAsync();
        await LoginAsync(email, TenantPassword);
        Assert.Equal(403, (await Context.APIRequest.GetAsync("/api/products")).Status);
        var me = await Context.APIRequest.GetAsync("/api/account/me");
        Assert.True(me.Ok);
    }

    private static StringContent JsonBody(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private ILocator Rows => Page.Locator(".mud-table-body tr.mud-table-row");
}
