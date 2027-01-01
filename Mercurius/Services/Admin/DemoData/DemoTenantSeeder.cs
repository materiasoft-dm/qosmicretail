using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Controllers.Api;
using Mercurius.Models;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Repo.Repositories.Auditing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Mercurius.Services.Admin.DemoData
{
    public sealed class DemoSeedRequest
    {
        public int TenantId { get; init; }
        /// <summary>The admin TenantProvisioningService created; becomes the owner.</summary>
        public string OwnerUserId { get; init; } = "";
        /// <summary>Every demo staff account gets this password.</summary>
        public string StaffPassword { get; init; } = "";
        /// <summary>Domain for the staff accounts' emails (the part after @ in the owner's email).</summary>
        public string EmailDomain { get; init; } = "";
        public int Days { get; init; } = 90;
        public int RandomSeed { get; init; } = 20261215;
        /// <summary>"Now" for the simulation; tests pin it.</summary>
        public DateTime? NowUtc { get; init; }
    }

    public sealed class DemoSeedSummary
    {
        public int Products { get; set; }
        public int Customers { get; set; }
        public int Suppliers { get; set; }
        public int Staff { get; set; }
        public int Sales { get; set; }
        public int WholesaleOrders { get; set; }
        public int Refunds { get; set; }
        public int Adjustments { get; set; }
        public int PurchaseOrders { get; set; }
        public int Deliveries { get; set; }
        public decimal SalesTotal { get; set; }
        public List<string> StaffEmails { get; } = new();
    }

    /// <summary>
    /// Fills a freshly provisioned tenant with a believable Philippine pharmacy: two branches, staff in
    /// four roles, ~300 products, suppliers, customers, and <see cref="DemoSeedRequest.Days"/> days of
    /// history played forward day by day so every number agrees with every other: deliveries against
    /// purchase orders start FIFO batches, sales draw from them (the same batch rule as
    /// <see cref="BatchPricingService"/>), stock running low raises the next purchase order, refunds put
    /// units back on their batch, write-offs and a monthly stock count adjust stock. The end state is
    /// what the app itself would have produced, so every screen and report works on it.
    ///
    /// Runs with the tenant scope set to the demo tenant and with auditing suppressed (one audit row
    /// says the demo data was created instead of ~15,000 "created" rows). It only ever writes rows
    /// carrying the demo tenant's id and refuses to run on a tenant that already has products.
    /// </summary>
    public class DemoTenantSeeder
    {
        private static readonly TimeSpan Manila = TimeSpan.FromHours(8);

        private readonly MercuriusDbContext _db;
        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<MercuriusUser> _userManager;
        private readonly RoleManager<MercuriusRole> _roleManager;
        private readonly ILogger<DemoTenantSeeder> _logger;

        public DemoTenantSeeder(MercuriusDbContext db, IUnitOfWork unitOfWork, UserManager<MercuriusUser> userManager,
            RoleManager<MercuriusRole> roleManager, ILogger<DemoTenantSeeder> logger)
        {
            _db = db;
            _unitOfWork = unitOfWork;
            _userManager = userManager;
            _roleManager = roleManager;
            _logger = logger;
        }

        // ------------------------------------------------------------------ simulation state

        private sealed class Sku
        {
            public Product Entity = null!;
            public DemoCatalog.ProductRow Row = null!;
            public bool SoldByPiece;
            public int[] LineQuantities = { 1 };
            public double PickWeight;
            public double ExpectedDaily;
            public decimal Stock;
            public decimal ReorderPoint;
            public decimal OrderQuantity;
            public decimal Cost;
            public decimal Price;
            public int Supplier;
            public int AltSupplier;
            public decimal AltCostFactor = 1m;
            public bool OnOrder;
            public bool StopReorderingNearEnd;
            public bool HasExpiry;
            public List<MedicineBatch> Batches = new();
        }

        private sealed class PendingRefund
        {
            public DateTime AtUtc;
            public Invoice Invoice = null!;
            public InvoiceItem Item = null!;
            public Sku Sku = null!;
            public decimal Quantity;
            public string Reason = "";
            public bool Restock;
            public Guid By;
        }

        private sealed class RefundRecord
        {
            public PendingRefund Pending = null!;
            public Adjustment? RestockAdjustment;
        }

        private sealed class PendingDelivery
        {
            public DateTime ArriveUtc;
            public PurchaseOrder Order = null!;
            public int Supplier;
            public List<(Sku Sku, decimal Quantity, decimal Cost)> Lines = new();
        }

        private Random _rng = new(1);
        private int _tenantId;
        private DateTime _nowUtc;
        private readonly List<Sku> _skus = new();
        private readonly List<Supplier> _suppliers = new();
        private readonly List<Customer> _customers = new();
        private readonly List<Customer> _businessCustomers = new();
        private readonly List<Location> _branches = new();
        private readonly Dictionary<string, AdjustmentReason> _adjustmentReasons = new();
        private readonly Dictionary<string, RefundReason> _refundReasons = new();
        private readonly List<Invoice> _invoices = new();
        private readonly List<Adjustment> _adjustments = new();
        private readonly List<PurchaseOrder> _orders = new();
        private readonly List<ShipmentArrival> _shipments = new();
        private readonly List<PendingRefund> _scheduledRefunds = new();
        private readonly List<RefundRecord> _refunds = new();
        private readonly List<PendingDelivery> _deliveries = new();
        private readonly List<(StockCount Line, Adjustment? Adjustment)> _countLines = new();
        private readonly List<StockCountSheet> _sheets = new();
        private Guid _owner, _pharmacistMain, _pharmacistBranch, _cashierAm, _cashierPm, _cashierBranch, _clerk;
        private readonly DemoSeedSummary _summary = new();
        private int _batchSerial = 1000;

        public async Task<DemoSeedSummary> SeedAsync(DemoSeedRequest request, Action<string> progress, CancellationToken ct)
        {
            _tenantId = request.TenantId;
            _rng = new Random(request.RandomSeed);
            _nowUtc = request.NowUtc ?? DateTime.UtcNow;

            if (await _db.Products.IgnoreQueryFilters().AnyAsync(p => p.TenantId == _tenantId, ct))
            {
                throw new InvalidOperationException("This business already has products; demo data is only added to an empty business.");
            }

            using var auditOff = AuditSuppression.Begin();
            _db.ChangeTracker.AutoDetectChangesEnabled = false;
            await _unitOfWork.BeginTransactionAsync(ct);
            try
            {
                progress("Setting up branches, roles and staff");
                await SetUpBusinessAsync(ct);
                await SetUpStaffAsync(request, ct);

                progress("Adding suppliers, customers and products");
                await SetUpReferenceDataAsync(ct);
                await SetUpProductsAsync(ct);

                progress($"Playing {request.Days} days of sales, deliveries and stock changes");
                Simulate(request.Days);

                progress($"Saving {_invoices.Count:N0} sales and their stock movements");
                SaveSimulation();
                await SaveAsync(ct);

                progress("Saving refunds and the stock count");
                SaveRefundsAndCounts();
                FinishProducts();
                await SaveAsync(ct);

                await _unitOfWork.CommitTransactionAsync(ct);
            }
            catch
            {
                try { await _unitOfWork.RollbackTransactionAsync(CancellationToken.None); }
                catch (InvalidOperationException) { }
                throw;
            }
            finally
            {
                _db.ChangeTracker.AutoDetectChangesEnabled = true;
            }

            _summary.Products = _skus.Count;
            _summary.Customers = _customers.Count + _businessCustomers.Count;
            _summary.Suppliers = _suppliers.Count;
            _summary.Sales = _invoices.Count(i => i.SourceChannel != WholesaleApiController.SourceChannel);
            _summary.WholesaleOrders = _invoices.Count(i => i.SourceChannel == WholesaleApiController.SourceChannel);
            _summary.Refunds = _refunds.Count;
            _summary.Adjustments = _adjustments.Count + _refunds.Count(r => r.RestockAdjustment != null);
            _summary.PurchaseOrders = _orders.Count;
            _summary.Deliveries = _shipments.Count;
            _summary.SalesTotal = _invoices.SelectMany(i => i.InvoiceItems).Sum(LineTotal);
            return _summary;
        }

        private async Task SaveAsync(CancellationToken ct)
        {
            _db.ChangeTracker.DetectChanges();
            await _db.SaveChangesAsync(ct);
        }

        // ------------------------------------------------------------------ business, staff

        private async Task SetUpBusinessAsync(CancellationToken ct)
        {
            var tenant = await _db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == _tenantId, ct);
            tenant.Address ??= "128 Katipunan Avenue, Loyola Heights, Quezon City";
            tenant.ContactNumber ??= "(02) 8123 4567";

            await PharmacySeedData.SeedAsync(_unitOfWork, _db, _tenantId, _logger);

            var main = await _db.Locations.IgnoreQueryFilters().Where(l => l.TenantId == _tenantId).OrderBy(l => l.Id).FirstAsync(ct);
            main.MetaMonthlyTargetSalesCount = 450000m;
            var mainAddress = await _db.Addresses.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.Id == main.AddressId, ct);
            if (mainAddress != null && string.IsNullOrEmpty(mainAddress.Line1))
            {
                mainAddress.Line1 = "128 Katipunan Avenue";
                mainAddress.Line2 = "Loyola Heights";
                mainAddress.CityTown = "Quezon City";
                mainAddress.Province = "Metro Manila";
                mainAddress.Country = "Philippines";
            }
            var mainContact = await _db.ContactInformations.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == main.ContactInformationId, ct);
            if (mainContact != null && string.IsNullOrEmpty(mainContact.PhoneNumber))
            {
                mainContact.PhoneNumber = "(02) 8123 4567";
                mainContact.MobilePhoneNumber = "0917 555 0128";
            }

            var address = new Address
            {
                TenantId = _tenantId, Line1 = "45 J.P. Rizal Street", Line2 = "Concepcion Uno", CityTown = "Marikina City",
                Province = "Metro Manila", Country = "Philippines", IsActive = true, CreatedDate = _nowUtc
            };
            var contact = new ContactInformation { TenantId = _tenantId, PhoneNumber = "(02) 8941 2020", MobilePhoneNumber = "0918 555 0045" };
            var second = new Location
            {
                TenantId = _tenantId, Name = "Marikina Branch", Address = address, ContactInformation = contact,
                MetaMonthlyTargetSalesCount = 250000m, IsActive = true
            };
            _db.Add(second);
            await SaveAsync(ct);
            _branches.Add(main);
            _branches.Add(second);

            // Sales targets in pesos (what the dashboard's target tiles read).
            foreach (var (branch, daily, monthly) in new[] { (main, 10000m, 300000m), (second, 6000m, 170000m) })
            {
                _db.Add(new LocationSetting { TenantId = _tenantId, LocationId = branch.Id, SettingCode = LocationSettingKeys.DailySalesTargetAmount, SettingValue = daily.ToString(CultureInfo.InvariantCulture) });
                _db.Add(new LocationSetting { TenantId = _tenantId, LocationId = branch.Id, SettingCode = LocationSettingKeys.MonthlySalesTargetAmount, SettingValue = monthly.ToString(CultureInfo.InvariantCulture) });
            }
            await SaveAsync(ct);
        }

        private static readonly Dictionary<string, string[]> RolePermissions = new()
        {
            ["Pharmacist"] = new[]
            {
                ModuleRegistry.Pages.HOME_PAGE, ModuleRegistry.Pages.CLIENT_DASHBOARD,
                ModuleRegistry.Pages.CLIENT_DASHBOARD_DailySalesWidget, ModuleRegistry.Pages.CLIENT_DASHBOARD_ItemsSoldTodayWidget,
                ModuleRegistry.Pages.CLIENT_DASHBOARD_StockWarningWidget, ModuleRegistry.Pages.CLIENT_DASHBOARD_ShortcutWidget,
                ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlySalesWidget, ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlyTargetWidget,
                ModuleRegistry.Pages.PRODUCTS_INDEX, ModuleRegistry.Pages.PRODUCTS_INDEX_SHOW_COST, ModuleRegistry.Pages.PRODUCTS_CREATE,
                ModuleRegistry.Pages.PRODUCTS_CREATE_SHOW_COST, ModuleRegistry.Pages.PRODUCTS_EDIT, ModuleRegistry.Pages.PRODUCT_HISTORY,
                ModuleRegistry.Pages.NEWSALE_CREATE, ModuleRegistry.Pages.INVOICE_INDEX, ModuleRegistry.Pages.INVOICE_VIEW,
                ModuleRegistry.Pages.INVOICE_VIEW_SHOWCOST, ModuleRegistry.Pages.REFUND_CREATE,
                ModuleRegistry.Pages.CUSTOMER_LIST, ModuleRegistry.Pages.CUSTOMER_ADD, ModuleRegistry.Pages.CUSTOMER_EDIT, ModuleRegistry.Pages.CUSTOMER_VIEW,
                ModuleRegistry.Pages.ADJUSTMENTS_CREATE, ModuleRegistry.Pages.ADJUSTMENTS_INDEX, ModuleRegistry.Pages.ADJUSTMENTS_VIEW,
                ModuleRegistry.Pages.STOCK_COUNT, ModuleRegistry.Pages.STOCK_COUNT_APPROVE,
                ModuleRegistry.Pages.SHIPMENT_CREATE, ModuleRegistry.Pages.SHIPMENT_LIST, ModuleRegistry.Pages.SHIPMENT_VIEW,
                ModuleRegistry.Pages.SHIPMENT_VIEW_COSTPRICE, ModuleRegistry.Pages.SHIPMENT_VIEW_SALESPRICE,
                ModuleRegistry.Pages.PURCHASE_ORDERS_LIST, ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE, ModuleRegistry.Pages.PURCHASE_ORDERS_EDIT,
                ModuleRegistry.Pages.REPORT_SALES, ModuleRegistry.Pages.REPORT_SALES_PRINT, ModuleRegistry.Pages.REPORT_INVENTORY,
                ModuleRegistry.Pages.REPORT_REFUND, ModuleRegistry.Pages.REPORT_ADJUSTMENTS, ModuleRegistry.Pages.REPORT_SUPPLIER_PRICES,
                ModuleRegistry.Pages.WHOLESALE_INDEX, ModuleRegistry.Pages.WHOLESALE_VIEW, ModuleRegistry.Pages.WHOLESALE_CREATE,
                ModuleRegistry.Pages.WHOLESALE_RECORD_PAYMENT,
            },
            ["Cashier"] = new[]
            {
                ModuleRegistry.Pages.HOME_PAGE, ModuleRegistry.Pages.CLIENT_DASHBOARD,
                ModuleRegistry.Pages.CLIENT_DASHBOARD_DailySalesWidget, ModuleRegistry.Pages.CLIENT_DASHBOARD_ItemsSoldTodayWidget,
                ModuleRegistry.Pages.CLIENT_DASHBOARD_ShortcutWidget,
                ModuleRegistry.Pages.PRODUCTS_INDEX, ModuleRegistry.Pages.PRODUCTS_SAVE_BARCODE, ModuleRegistry.Pages.NEWSALE_CREATE,
                ModuleRegistry.Pages.INVOICE_INDEX, ModuleRegistry.Pages.INVOICE_VIEW,
                ModuleRegistry.Pages.CUSTOMER_LIST, ModuleRegistry.Pages.CUSTOMER_ADD, ModuleRegistry.Pages.CUSTOMER_EDIT, ModuleRegistry.Pages.CUSTOMER_VIEW,
                ModuleRegistry.Pages.STOCK_COUNT,
            },
            ["Inventory Clerk"] = new[]
            {
                ModuleRegistry.Pages.HOME_PAGE, ModuleRegistry.Pages.CLIENT_DASHBOARD,
                ModuleRegistry.Pages.CLIENT_DASHBOARD_StockWarningWidget, ModuleRegistry.Pages.CLIENT_DASHBOARD_ShortcutWidget,
                ModuleRegistry.Pages.PRODUCTS_INDEX, ModuleRegistry.Pages.PRODUCTS_INDEX_SHOW_COST, ModuleRegistry.Pages.PRODUCTS_CREATE,
                ModuleRegistry.Pages.PRODUCTS_CREATE_SHOW_COST, ModuleRegistry.Pages.PRODUCTS_EDIT, ModuleRegistry.Pages.PRODUCT_HISTORY,
                ModuleRegistry.Pages.SHIPMENT_CREATE, ModuleRegistry.Pages.SHIPMENT_LIST, ModuleRegistry.Pages.SHIPMENT_VIEW,
                ModuleRegistry.Pages.SHIPMENT_EDIT, ModuleRegistry.Pages.SHIPMENT_VIEW_COSTPRICE, ModuleRegistry.Pages.SHIPMENT_VIEW_SALESPRICE,
                ModuleRegistry.Pages.ADJUSTMENTS_CREATE, ModuleRegistry.Pages.ADJUSTMENTS_INDEX, ModuleRegistry.Pages.ADJUSTMENTS_VIEW,
                ModuleRegistry.Pages.STOCK_COUNT,
                ModuleRegistry.Pages.PURCHASE_ORDERS_LIST, ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE, ModuleRegistry.Pages.PURCHASE_ORDERS_EDIT,
                ModuleRegistry.Pages.REPORT_INVENTORY, ModuleRegistry.Pages.REPORT_SUPPLIER_PRICES, ModuleRegistry.Pages.CONFIG_SUPPLIERS,
            },
        };

        private async Task SetUpStaffAsync(DemoSeedRequest request, CancellationToken ct)
        {
            foreach (var (roleName, pages) in RolePermissions)
            {
                var role = await _roleManager.FindByNameAsync(roleName);
                if (role == null)
                {
                    role = new MercuriusRole(roleName) { TenantId = _tenantId };
                    Check(await _roleManager.CreateAsync(role), roleName);
                }
                foreach (var page in pages.Distinct())
                {
                    Check(await _roleManager.AddClaimAsync(role, new Claim(MercuriusClaimTypes.AccessPages, page)), roleName);
                }
            }

            var ownerUser = await _userManager.FindByIdAsync(request.OwnerUserId)
                ?? throw new InvalidOperationException("The demo business's admin account wasn't found.");
            var ownerRow = DemoCatalog.Staff[0];
            ownerUser.FirstName = ownerRow.FirstName;
            ownerUser.LastName = ownerRow.LastName;
            Check(await _userManager.UpdateAsync(ownerUser), ownerUser.Email ?? "owner");
            _owner = Guid.Parse(ownerUser.Id);
            _summary.StaffEmails.Add($"{ownerUser.Email} (Administrator, owner)");

            var ids = new Dictionary<string, Guid>();
            foreach (var member in DemoCatalog.Staff.Skip(1))
            {
                var email = $"{member.EmailLocalPart}@{request.EmailDomain}";
                if (await _userManager.FindByEmailAsync(email) != null)
                {
                    throw new InvalidOperationException($"The email {email} is already used by another account.");
                }
                var user = new MercuriusUser
                {
                    UserName = email, Email = email, EmailConfirmed = true, FirstName = member.FirstName, LastName = member.LastName,
                    IsActive = true, TenantId = _tenantId
                };
                Check(await _userManager.CreateAsync(user, request.StaffPassword), email);
                Check(await _userManager.AddToRoleAsync(user, member.Role), email);
                _db.Add(new UserCurrentLocation { UserId = user.Id, LocationId = _branches[member.Branch].Id });
                ids[member.EmailLocalPart] = Guid.Parse(user.Id);
                _summary.StaffEmails.Add($"{email} ({member.Role}, {_branches[member.Branch].Name})");
            }
            await SaveAsync(ct);
            _summary.Staff = DemoCatalog.Staff.Length;

            _pharmacistMain = ids["ramon.dizon"];
            _pharmacistBranch = ids["kristine.soriano"];
            _cashierAm = ids["jericho.manalo"];
            _cashierPm = ids["angelica.pascual"];
            _cashierBranch = ids["paolo.aguilar"];
            _clerk = ids["liza.navarro"];
        }

        private static void Check(IdentityResult result, string what)
        {
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"{what}: {string.Join(" ", result.Errors.Select(e => e.Description))}");
            }
        }

        // ------------------------------------------------------------------ reference data

        // Why the demo's customers return things, and whether the item goes back on the shelf.
        private static readonly (string Reason, bool Restock)[] RefundMix =
        {
            ("Wrong item", true), ("Prescription changed", true), ("Allergy or side effect", false),
            ("Damaged or defective", false), ("Customer changed mind", true),
        };

        private async Task SetUpReferenceDataAsync(CancellationToken ct)
        {
            foreach (var name in DemoCatalog.Suppliers)
            {
                var supplier = new Supplier { TenantId = _tenantId, Name = name, IsActive = true };
                _suppliers.Add(supplier);
                _db.Add(supplier);
            }

            void Reason(string name, string description, bool inbound, string css) =>
                _adjustmentReasons[name] = new AdjustmentReason { TenantId = _tenantId, Name = name, Description = description, IsInbound = inbound, IsActive = true, CssClass = css };
            Reason("Damaged", "Broken, crushed or water-damaged stock written off.", false, "badge-light-danger");
            Reason("Expired", "Stock past its expiry date, pulled from the shelf.", false, "badge-light-dark");
            Reason("Internal use", "Used in the store (BP checks, first aid for staff).", false, "badge-light-warning");
            Reason("Found during recount", "Units found that weren't on the system.", true, "badge-light-success");
            Reason("Refund", "Stock restored from a customer refund.", true, "badge-light-info");
            Reason(StockCountApiController.MoreReason, "Monthly stock count found more than the system had.", true, "badge-light-success");
            Reason(StockCountApiController.LessReason, "Monthly stock count found less than the system had.", false, "badge-light-danger");
            foreach (var reason in _adjustmentReasons.Values) _db.Add(reason);

            // The new business came with its refund reasons (StarterCatalog).
            var refundReasons = await _db.RefundReasons.IgnoreQueryFilters().Where(r => r.TenantId == _tenantId).ToListAsync(ct);
            foreach (var (name, _) in RefundMix) _refundReasons[name] = refundReasons.Single(r => r.Name == name);

            // Customers join over the last four months, so "new customers this month" has numbers.
            var used = new HashSet<string>();
            for (var i = 0; i < 80; i++)
            {
                string first, last;
                do
                {
                    first = Pick(DemoCatalog.FirstNames);
                    last = Pick(DemoCatalog.LastNames);
                } while (!used.Add(first + " " + last));

                var created = _nowUtc.AddDays(-_rng.Next(3, 125)).AddHours(-_rng.Next(0, 10));
                var senior = _rng.NextDouble() < 0.22;
                var customer = new Customer
                {
                    TenantId = _tenantId,
                    FirstName = first,
                    MiddleName = "",
                    LastName = last,
                    ContactNumber = $"09{_rng.Next(15, 99)} {_rng.Next(100, 999)} {_rng.Next(1000, 9999)}",
                    EmailAddress = _rng.NextDouble() < 0.4 ? $"{DemoCatalog.Slug(first)}.{DemoCatalog.Slug(last)}{_rng.Next(1, 99)}@example.com" : "",
                    IsActive = true,
                    CreatedDate = created,
                    CreatedBy = _owner,
                    Age = senior ? _rng.Next(60, 86) : _rng.Next(19, 60),
                    Gender = _rng.NextDouble() < 0.55 ? "Female" : "Male",
                    BloodType = _rng.NextDouble() < 0.5 ? Pick(new[] { "O+", "A+", "B+", "AB+", "O-" }) : null,
                    Allergies = _rng.NextDouble() < 0.3 ? Pick(DemoCatalog.Allergies) : null,
                    MedicalHistory = senior || _rng.NextDouble() < 0.25 ? Pick(DemoCatalog.Conditions) : null,
                };
                _customers.Add(customer);
                _db.Add(customer);
            }
            foreach (var name in DemoCatalog.BusinessCustomers)
            {
                var customer = new Customer
                {
                    TenantId = _tenantId, FirstName = name, MiddleName = "", LastName = "",
                    ContactNumber = $"(02) 8{_rng.Next(100, 999)} {_rng.Next(1000, 9999)}",
                    EmailAddress = $"purchasing@{DemoCatalog.Slug(name)}.example.com",
                    Tinnumber = $"{_rng.Next(100, 999)}-{_rng.Next(100, 999)}-{_rng.Next(100, 999)}-000",
                    IsActive = true, CreatedDate = _nowUtc.AddDays(-_rng.Next(100, 130)), CreatedBy = _owner
                };
                _businessCustomers.Add(customer);
                _db.Add(customer);
            }
            await SaveAsync(ct);
        }

        private async Task SetUpProductsAsync(CancellationToken ct)
        {
            var categories = await _db.ProductCategories.IgnoreQueryFilters().Where(c => c.TenantId == _tenantId).ToDictionaryAsync(c => c.Name, ct);
            var fields = await _db.CategoryFields.IgnoreQueryFilters().Where(f => f.TenantId == _tenantId).ToListAsync(ct);
            var rows = DemoCatalog.LoadProducts();
            var start = _nowUtc.AddDays(-120);

            var lineBudget = 105.0; // ticket lines per day across both branches
            var serial = 1;
            var pendingFields = new List<(Product Product, int FieldId, string Value)>();
            foreach (var row in rows)
            {
                var categoryName = DemoCatalog.CategoryNames[row.Category];
                var category = categories[categoryName];
                var byPiece = row.Form is "Tablet" or "Capsule" or "Softgel" or "Lozenge";
                var sku = new Sku
                {
                    Row = row,
                    SoldByPiece = byPiece,
                    LineQuantities = !byPiece ? new[] { 1, 1, 1, 1, 1, 2, 2, 3 }
                        : row.Category == "RX" ? new[] { 7, 10, 14, 20, 21, 30, 30, 30, 60 }
                        : new[] { 1, 2, 2, 4, 4, 6, 10, 10, 20, 30 },
                    Cost = row.Cost,
                    Price = row.Price,
                    HasExpiry = row.Category is "RX" or "OTC" or "VIT" or "FP" || (row.Category is "BABY" or "FA" && row.Form == null && _rng.NextDouble() < 0.5),
                };
                sku.PickWeight = row.DailyUnits / sku.LineQuantities.Average();
                sku.Supplier = SupplierFor(row);
                sku.AltSupplier = row.Category is "RX" or "OTC" or "VIT" ? _rng.Next(0, 6) : _rng.Next(6, _suppliers.Count);
                if (sku.AltSupplier == sku.Supplier) sku.AltSupplier = sku.Supplier < 6 ? (sku.Supplier + 1) % 6 : sku.Supplier == 7 ? 8 : 7;
                sku.AltCostFactor = 0.94m + (decimal)_rng.NextDouble() * 0.12m;

                var code = $"{row.Category}-{serial++:0000}";
                var product = new Product
                {
                    TenantId = _tenantId,
                    ProductCode = code,
                    Barcode = Ean13("480" + _rng.Next(1000, 9999).ToString(CultureInfo.InvariantCulture) + _rng.Next(10000, 99999).ToString(CultureInfo.InvariantCulture)),
                    Name = row.Name,
                    GenericName = row.Generic != null ? $"{row.Generic} {row.Strength}".Trim() : null,
                    Description = row.Generic != null ? $"{row.Generic} {row.Strength}".Trim() : "",
                    ProductCategoryId = category.Id,
                    CreateDate = start.AddMinutes(serial),
                    CreatedBy = _owner,
                    IsActive = true,
                    Note = "",
                    CustomWarning = row.Category == "RX" ? "Prescription required" : "",
                    Model = "",
                    CurrentCostPrice = row.Cost,
                    CurrentSalePrice = row.Price,
                    WholesalePrice = row.Category is "RX" or "OTC" or "VIT" or "MED" or "FA" ? RoundPrice(row.Price * 0.88m) : null,
                    MarkUpPercentage = Math.Round((row.Price - row.Cost) / row.Cost * 100m, 2),
                    ImageFilename = "",
                };
                sku.Entity = product;
                _db.Add(product);
                foreach (var (name, value) in FieldValues(row))
                {
                    var field = fields.FirstOrDefault(f => f.CategoryId == category.Id && f.FieldName == name);
                    if (field != null && !string.IsNullOrEmpty(value))
                    {
                        pendingFields.Add((product, field.Id, value));
                    }
                }
                _skus.Add(sku);
            }

            var totalWeight = _skus.Sum(s => s.PickWeight);
            foreach (var sku in _skus)
            {
                sku.ExpectedDaily = lineBudget * sku.PickWeight / totalWeight * sku.LineQuantities.Average();
                var packSize = sku.SoldByPiece ? (sku.ExpectedDaily > 20 ? 100m : sku.ExpectedDaily > 4 ? 50m : 10m) : (sku.ExpectedDaily > 2 ? 12m : sku.ExpectedDaily > 0.6 ? 6m : 1m);
                sku.ReorderPoint = Math.Max(packSize == 1m ? 1m : Math.Min(10m, packSize / 2), Math.Ceiling((decimal)(sku.ExpectedDaily * 3)));
                sku.OrderQuantity = Math.Max(sku.SoldByPiece ? packSize : Math.Max(3m, packSize), Math.Ceiling((decimal)(sku.ExpectedDaily * 24) / packSize) * packSize);
                sku.Entity.LowStockCount = sku.ReorderPoint;
                sku.Entity.LeadTimeDays = _rng.Next(2, 5);
            }

            // A few slow movers stop being reordered near the end, so the dashboard has low-stock and
            // out-of-stock items to show.
            foreach (var sku in _skus.Where(s => s.ExpectedDaily is > 0.3 and < 6).OrderBy(_ => _rng.Next()).Take(5))
            {
                sku.StopReorderingNearEnd = true;
            }
            await SaveAsync(ct);
            foreach (var (product, fieldId, value) in pendingFields)
            {
                _db.Add(new ProductField { ProductId = product.Id, CategoryFieldId = fieldId, Value = value, IsActive = true });
            }
            await SaveAsync(ct);
        }

        private int SupplierFor(DemoCatalog.ProductRow row)
        {
            if (row.Name.Contains("RiteMed", StringComparison.OrdinalIgnoreCase)) return 3;
            return row.Category switch
            {
                "RX" => _rng.Next(0, 6) switch { 0 or 1 => 0, 2 or 3 => 1, 4 => 4, _ => 5 },
                "OTC" or "VIT" => _rng.Next(0, 3),
                "FP" => _rng.NextDouble() < 0.5 ? 2 : 6,
                "PC" => 9,
                "BABY" => _rng.NextDouble() < 0.6 ? 10 : 9,
                "MED" or "FA" => _rng.NextDouble() < 0.7 ? 7 : 8,
                "DEV" => 11,
                _ => 8,
            };
        }

        private static IEnumerable<(string, string?)> FieldValues(DemoCatalog.ProductRow row)
        {
            var unit = row.Form switch
            {
                "Tablet" or "Chewable" => "Tablet",
                "Capsule" or "Softgel" => "Capsule",
                "Syrup" or "Suspension" or "Drops" or "Liquid" => "mL",
                "Cream" or "Ointment" or "Powder" => "g",
                "Kit" => "Kit",
                "Pack" => "Pack",
                "Box" => "Box",
                "Roll" => "Roll",
                _ => "Piece",
            };
            yield return ("UnitOfMeasure", unit);
            if (row.Category is "RX" or "OTC")
            {
                yield return ("GenericName", row.Generic);
                yield return ("Strength", row.Strength);
                yield return ("DosageForm", row.Form);
                if (row.Category == "RX")
                {
                    yield return ("RegulatoryClass", row.Generic is "Tramadol" or "Pregabalin" or "Gabapentin" ? "S2 (Controlled)" : "Rx");
                    yield return ("StorageRequirement", row.Generic?.Contains("Insulin") == true ? "Refrigerated (2-8°C)" : "Room Temperature");
                }
                else
                {
                    yield return ("AgeRestriction", row.Name.Contains("Kids") || row.Name.Contains("Syrup") ? "None" : "12+");
                }
            }
            else if (row.Category == "VIT")
            {
                yield return ("Form", row.Form switch { "Syrup" or "Suspension" => "Liquid", null => "Tablet", var f => f });
            }
            else if (row.Category == "BABY")
            {
                yield return ("AgeRange", row.Name.Contains("0-6") ? "0-3 months" : row.Name.Contains("Cerelac") ? "6-12 months" : "All Ages");
            }
        }

        // ------------------------------------------------------------------ simulation

        private void Simulate(int days)
        {
            var today = LocalDate(_nowUtc);
            var firstDay = today.AddDays(-days);

            // Opening stock: every supplier delivers against a purchase order a few days before the
            // first sale; the slow movers' first batch expires inside the period or soon after it.
            var openingDay = firstDay.AddDays(-4);
            foreach (var group in _skus.GroupBy(s => s.Supplier))
            {
                var order = NewOrder(group.Key, At(openingDay.AddDays(-3), 10), group.Select(s => (s, s.OrderQuantity + RoundTo(s.OrderQuantity * (decimal)(_rng.NextDouble() * 0.3), s), s.Cost)));
                Receive(new PendingDelivery { ArriveUtc = At(openingDay, 10 + _rng.Next(0, 6)), Order = order, Supplier = group.Key, Lines = order.Items.Select(i => (_skus.First(s => s.Entity == i.Product), i.Quantity, i.EstimatedUnitCost ?? 0)).ToList() },
                    expiringSoon: true);
            }

            DateOnly? previousMonthEnd = null;
            for (var day = firstDay; day <= today; day = day.AddDays(1))
            {
                var dayStart = At(day, 0);
                var dayEnd = At(day.AddDays(1), 0);

                // Deliveries and refunds land at their own time; doing them before the day's sales is
                // close enough and keeps stock from going negative.
                foreach (var delivery in _deliveries.Where(d => d.ArriveUtc < dayEnd && d.ArriveUtc <= _nowUtc).OrderBy(d => d.ArriveUtc).ToList())
                {
                    _deliveries.Remove(delivery);
                    Receive(delivery, expiringSoon: false);
                }
                foreach (var refund in _scheduledRefunds.Where(r => r.AtUtc < dayEnd && r.AtUtc <= _nowUtc).OrderBy(r => r.AtUtc).ToList())
                {
                    _scheduledRefunds.Remove(refund);
                    Refund(refund);
                }
                WriteOffExpired(day);

                SellDay(day, 0);
                SellDay(day, 1);
                if (day.DayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Friday && day < today) Wholesale(day);
                if (_rng.NextDouble() < 0.3 && day < today) RandomAdjustment(day);

                if (day.Day == DateTime.DaysInMonth(day.Year, day.Month) && day < today) previousMonthEnd = day;
                if (day == today.AddDays(-1)) DraftCount(day);
                if (previousMonthEnd == day) MonthEndCount(day);

                if (day < today || _nowUtc > At(day, 18)) Reorder(day, today);
            }
            // Orders placed but not delivered yet stay open with whatever status their dates reached.
            foreach (var delivery in _deliveries)
            {
                delivery.Order.Status = delivery.Order.SentDate <= _nowUtc ? "OrderSent" : delivery.Order.ApprovedDate <= _nowUtc ? "Approved" : "PendingApproval";
                if (delivery.Order.Status != "OrderSent") { delivery.Order.SentBy = null; delivery.Order.SentDate = null; }
                if (delivery.Order.Status == "PendingApproval") { delivery.Order.ApprovedBy = null; delivery.Order.ApprovedDate = null; }
            }
        }

        private void SellDay(DateOnly day, int branch)
        {
            var baseCount = branch == 0 ? 34.0 : 20.0;
            var factor = day.DayOfWeek switch { DayOfWeek.Saturday => 1.2, DayOfWeek.Sunday => 0.8, DayOfWeek.Monday => 1.1, _ => 1.0 };
            if (day.Day is 15 or 16 or 30 or 31 or 1) factor *= 1.25; // payday
            if (day.Month == 12 && day.Day >= 15) factor *= 1.15;     // Christmas season
            var count = (int)Math.Round(baseCount * factor * (0.8 + _rng.NextDouble() * 0.4));
            var times = Enumerable.Range(0, count).Select(_ => SaleTime(day)).Where(t => t <= _nowUtc).OrderBy(t => t).ToList();

            foreach (var time in times)
            {
                var local = time + Manila;
                var cashier = branch == 1
                    ? (_rng.NextDouble() < 0.2 ? _pharmacistBranch : _cashierBranch)
                    : _rng.NextDouble() < 0.15 ? _pharmacistMain : local.Hour < 15 ? _cashierAm : _cashierPm;
                var syncId = Guid.NewGuid();
                var invoice = new Invoice
                {
                    TenantId = _tenantId, SyncId = syncId, InvoiceDate = time, InvoiceNumber = SaleRecorder.NewInvoiceNumber(time, syncId),
                    InvoiceDueDate = DateTime.MinValue, LocationId = _branches[branch].Id, StatusId = (int)StatusCollection.InvoiceStatus.Completed,
                    CreatedDate = time, CreatedBy = cashier, UpdatedDate = time, SourceChannel = "Web",
                };

                var lines = 1 + (_rng.NextDouble() < 0.45 ? 1 : 0) + (_rng.NextDouble() < 0.25 ? 1 : 0) + (_rng.NextDouble() < 0.1 ? 1 : 0);
                var taken = new HashSet<Sku>();
                for (var i = 0; i < lines; i++)
                {
                    var sku = PickSku();
                    if (!taken.Add(sku)) continue;
                    var qty = (decimal)Pick(sku.LineQuantities);
                    if (sku.Stock < qty) qty = Math.Floor(sku.Stock);
                    if (qty <= 0) continue;
                    var item = SellLine(sku, qty, null);
                    invoice.InvoiceItems.Add(item);
                }
                if (invoice.InvoiceItems.Count == 0) continue;

                var customers = _customers.Where(c => c.CreatedDate <= time).ToList();
                var senior = false;
                if (customers.Count > 0 && _rng.NextDouble() < 0.28)
                {
                    // A few regulars account for many of the named sales.
                    var customer = _rng.NextDouble() < 0.5 ? customers[_rng.Next(Math.Min(12, customers.Count))] : Pick(customers);
                    invoice.Customer = customer;
                    senior = customer.Age >= 60 && _rng.NextDouble() < 0.7;
                }
                if (senior)
                {
                    foreach (var item in invoice.InvoiceItems)
                    {
                        item.CustomTotalPrice = Math.Round(item.SalePrice * item.Quantity * 0.8m, 2);
                    }
                }

                var total = invoice.InvoiceItems.Sum(LineTotal);
                var card = _rng.NextDouble() < (total > 800 ? 0.4 : 0.15);
                invoice.PaymentMethod = card ? PaymentMethods.Card : PaymentMethods.Cash;
                invoice.PaidAmount = total;
                invoice.Notes = (senior ? "Senior citizen discount (20%) " : "") + (card ? "(Paid by card)" : "(Paid by cash)");
                invoice.Notes = invoice.Notes.Trim();
                _invoices.Add(invoice);

                // About one sale in 120 comes back.
                if (_rng.NextDouble() < 0.0085)
                {
                    var item = invoice.InvoiceItems.First();
                    var sku = _skus.First(s => s.Entity == item.Product);
                    var (reason, restock) = Pick(RefundMix);
                    _scheduledRefunds.Add(new PendingRefund
                    {
                        AtUtc = RefundTime(time),
                        Invoice = invoice, Item = item, Sku = sku,
                        Quantity = sku.SoldByPiece && item.Quantity > 4 && _rng.NextDouble() < 0.5 ? Math.Floor(item.Quantity / 2) : item.Quantity,
                        Reason = reason, Restock = restock,
                        By = branch == 1 ? _pharmacistBranch : _pharmacistMain,
                    });
                }
            }
        }

        private InvoiceItem SellLine(Sku sku, decimal qty, decimal? price)
        {
            var batches = sku.Batches.Where(b => b.RemainingQuantity > 0).OrderBy(b => b.ReceivedDate).ToList();
            var chosen = batches.FirstOrDefault(b => b.RemainingQuantity >= qty) ?? batches.LastOrDefault();
            var item = new InvoiceItem
            {
                TenantId = _tenantId, Product = sku.Entity, Quantity = qty,
                SalePrice = price ?? chosen?.UnitSalePrice ?? sku.Price,
                CostPrice = chosen?.UnitCost ?? sku.Cost,
                MedicineBatch = chosen, Remarks = "", StatusId = (int)StatusCollection.InvoiceStatus.Completed,
            };
            if (chosen != null)
            {
                var fromChosen = Math.Min(qty, chosen.RemainingQuantity);
                chosen.RemainingQuantity -= fromChosen;
                var shortfall = qty - fromChosen;
                foreach (var other in batches.Where(b => b != chosen))
                {
                    if (shortfall <= 0) break;
                    var take = Math.Min(shortfall, other.RemainingQuantity);
                    other.RemainingQuantity -= take;
                    shortfall -= take;
                }
            }
            sku.Stock -= qty;
            return item;
        }

        private void Wholesale(DateOnly day)
        {
            var time = At(day, 10 + _rng.Next(0, 6)).AddMinutes(_rng.Next(0, 60)).AddSeconds(_rng.Next(0, 60)).AddMilliseconds(_rng.Next(0, 1000));
            var customer = Pick(_businessCustomers);
            var syncId = Guid.NewGuid();
            var order = new Invoice
            {
                TenantId = _tenantId, SyncId = syncId, InvoiceDate = time,
                InvoiceNumber = SaleRecorder.NewInvoiceNumber(time, syncId).Replace("INV-", "WS-"),
                InvoiceDueDate = DateTime.MinValue, LocationId = _branches[0].Id, Customer = customer,
                CreatedDate = time, CreatedBy = _pharmacistMain, UpdatedDate = time, SourceChannel = WholesaleApiController.SourceChannel, Notes = "",
            };
            var candidates = _skus.Where(s => s.Entity.WholesalePrice != null && s.Stock > s.ReorderPoint * 2).OrderBy(_ => _rng.Next()).Take(_rng.Next(4, 9)).ToList();
            foreach (var sku in candidates)
            {
                var qty = sku.SoldByPiece ? _rng.Next(2, 11) * 10m : _rng.Next(4, 25);
                qty = Math.Min(qty, Math.Floor(sku.Stock - sku.ReorderPoint));
                if (qty <= 0) continue;
                var item = SellLine(sku, qty, sku.Entity.WholesalePrice);
                item.IsWholeSale = true;
                order.InvoiceItems.Add(item);
            }
            if (order.InvoiceItems.Count == 0) return;

            var total = order.InvoiceItems.Sum(LineTotal);
            var age = (_nowUtc - time).TotalDays;
            if (age > 35 || _rng.NextDouble() < 0.5)
            {
                order.StatusId = (int)StatusCollection.InvoiceStatus.Completed;
                order.PaidAmount = total;
                order.PaymentMethod = PaymentMethods.Cash;
            }
            else
            {
                order.InvoiceDueDate = LocalDate(time).AddDays(age > 20 ? 15 : 30).ToDateTime(TimeOnly.MinValue);
                if (_rng.NextDouble() < 0.5)
                {
                    order.StatusId = (int)StatusCollection.InvoiceStatus.PartiallyPaid;
                    order.PaidAmount = Math.Round(total * 0.5m / 100m) * 100m;
                }
                else
                {
                    order.StatusId = (int)StatusCollection.InvoiceStatus.DeferredPayment;
                    order.PaidAmount = 0;
                }
                order.Notes = "On account, 30 days";
            }
            _invoices.Add(order);
        }

        private void Refund(PendingRefund refund)
        {
            var record = new RefundRecord { Pending = refund };
            if (refund.Restock)
            {
                if (refund.Item.MedicineBatch != null) refund.Item.MedicineBatch.RemainingQuantity += refund.Quantity;
                refund.Sku.Stock += refund.Quantity;
                record.RestockAdjustment = new Adjustment
                {
                    TenantId = _tenantId, AdjustmentDate = refund.AtUtc, Reason = _adjustmentReasons["Refund"], Quantity = refund.Quantity,
                    CreatedBy = refund.By, CreatedDate = refund.AtUtc, Product = refund.Sku.Entity, LocationId = refund.Invoice.LocationId,
                    Note = $"Refund of {refund.Invoice.InvoiceNumber}", IsActive = true, Filenames = "",
                };
            }
            _refunds.Add(record);
        }

        private void RandomAdjustment(DateOnly day)
        {
            var time = At(day, 16 + _rng.Next(0, 4)).AddMinutes(_rng.Next(0, 60));
            var roll = _rng.NextDouble();
            var (reason, note) = roll < 0.6 ? ("Damaged", Pick(new[] { "Dropped during shelving", "Water damage from aircon leak", "Crushed box from delivery", "Blister pack torn" }))
                : roll < 0.85 ? ("Internal use", Pick(new[] { "Used for staff first aid", "Store BP monitor demo unit", "Given to customer as goodwill" }))
                : ("Found during recount", Pick(new[] { "Found behind the counter", "Misplaced in the stock room" }));
            var inbound = _adjustmentReasons[reason].IsInbound;
            var sku = Pick(_skus.Where(s => inbound || s.Stock > s.ReorderPoint).ToList());
            var qty = sku.SoldByPiece ? (reason == "Damaged" ? 10m : 2m) : 1m;
            Adjust(sku, reason, qty, time, reason == "Found during recount" ? _clerk : _rng.NextDouble() < 0.5 ? _clerk : _pharmacistMain, note);
        }

        private void WriteOffExpired(DateOnly day)
        {
            var cutoff = At(day, 0);
            foreach (var sku in _skus)
            {
                foreach (var batch in sku.Batches.Where(b => b.RemainingQuantity > 0 && b.ExpiryDate < cutoff && b.ExpiryDate != MedicineBatch.NoExpiry).ToList())
                {
                    var qty = batch.RemainingQuantity;
                    batch.RemainingQuantity = 0;
                    sku.Stock -= qty;
                    _adjustments.Add(new Adjustment
                    {
                        TenantId = _tenantId, AdjustmentDate = At(day, 9), Reason = _adjustmentReasons["Expired"], Quantity = qty,
                        CreatedBy = _clerk, CreatedDate = At(day, 9), Product = sku.Entity, LocationId = _branches[0].Id,
                        Note = $"Batch {batch.BatchNumber} expired {LocalDate(batch.ExpiryDate):MMM d}", IsActive = true, Filenames = "",
                    });
                }
            }
        }

        private Adjustment Adjust(Sku sku, string reasonName, decimal qty, DateTime time, Guid by, string note)
        {
            var reason = _adjustmentReasons[reasonName];
            if (!reason.IsInbound)
            {
                qty = Math.Min(qty, Math.Max(0, sku.Stock));
                var batches = sku.Batches.Where(b => b.RemainingQuantity > 0).OrderBy(b => b.ReceivedDate).ToList();
                var chosen = batches.FirstOrDefault(b => b.RemainingQuantity >= qty) ?? batches.LastOrDefault();
                if (chosen != null)
                {
                    var left = qty;
                    foreach (var b in new[] { chosen }.Concat(batches.Where(b => b != chosen)))
                    {
                        var take = Math.Min(left, b.RemainingQuantity);
                        b.RemainingQuantity -= take;
                        left -= take;
                        if (left <= 0) break;
                    }
                }
            }
            sku.Stock += reason.IsInbound ? qty : -qty;
            var adjustment = new Adjustment
            {
                TenantId = _tenantId, AdjustmentDate = time, Reason = reason, Quantity = qty, CreatedBy = by, CreatedDate = time,
                Product = sku.Entity, LocationId = _branches[0].Id, Note = note, IsActive = true, Filenames = "",
            };
            _adjustments.Add(adjustment);
            return adjustment;
        }

        private void MonthEndCount(DateOnly day)
        {
            var period = $"{day.Year:0000}-{day.Month:00}";
            var countedAt = At(day, 19);
            var sheet = new StockCountSheet
            {
                TenantId = _tenantId, Period = period, Status = StockCountSheet.Approved, LocationId = _branches[0].Id,
                CreatedDate = At(day, 17), CreatedBy = _clerk, SubmittedAt = At(day, 20), SubmittedBy = _clerk,
                ReviewedAt = At(day.AddDays(1), 9), ReviewedBy = _owner, ReviewNote = "Checked the variances with Liza. OK to post.",
            };
            _sheets.Add(sheet);
            foreach (var sku in _skus.Where(s => s.Stock > 0).OrderBy(_ => _rng.Next()).Take(70).OrderBy(s => s.Entity.Name))
            {
                var roll = _rng.NextDouble();
                var diff = roll < 0.12 ? -(sku.SoldByPiece ? _rng.Next(1, 11) : 1) : roll < 0.15 ? (sku.SoldByPiece ? _rng.Next(1, 6) : 1) : 0;
                if (sku.Stock + diff < 0) diff = 0;
                var line = new StockCount
                {
                    TenantId = _tenantId, Sheet = sheet, ProductId = 0, SystemQuantity = sku.Stock, CountedQuantity = sku.Stock + diff,
                    Difference = diff, CountedAt = countedAt, CountedBy = _clerk, UpdatedDate = countedAt,
                    Note = diff < 0 ? "Short on the shelf" : diff > 0 ? "Extra found in the stock room" : null,
                };
                sheet.Lines.Add(line);
                Adjustment? adjustment = null;
                if (diff != 0)
                {
                    adjustment = Adjust(sku, diff > 0 ? StockCountApiController.MoreReason : StockCountApiController.LessReason,
                        Math.Abs(diff), At(day.AddDays(1), 9), _owner, $"Monthly stock count {period}");
                }
                _countLines.Add((line, adjustment));
                _countSkus[line] = sku;
            }
        }

        private readonly Dictionary<StockCount, Sku> _countSkus = new();

        private void DraftCount(DateOnly day)
        {
            var period = $"{LocalDate(_nowUtc):yyyy-MM}";
            if (_sheets.Any(s => s.Period == period)) return;
            var sheet = new StockCountSheet
            {
                TenantId = _tenantId, Period = period, Status = StockCountSheet.Draft, LocationId = _branches[0].Id,
                CreatedDate = At(day, 18), CreatedBy = _clerk,
            };
            _sheets.Add(sheet);
            var countedAt = At(day, 19);
            foreach (var sku in _skus.Where(s => s.Row.Category is "PC" or "BABY" && s.Stock > 0).Take(24))
            {
                var diff = _rng.NextDouble() < 0.15 ? -1 : 0;
                var line = new StockCount
                {
                    TenantId = _tenantId, Sheet = sheet, SystemQuantity = sku.Stock, CountedQuantity = sku.Stock + diff, Difference = diff,
                    CountedAt = countedAt, CountedBy = _clerk, UpdatedDate = countedAt,
                };
                sheet.Lines.Add(line);
                _countLines.Add((line, null));
                _countSkus[line] = sku;
            }
        }

        // Medicine distributors are ordered from twice a week, everyone else weekly; anything that runs
        // out in between is ordered the same day.
        private static bool OrdersOn(int supplier, DayOfWeek day) => supplier < 6
            ? (supplier % 2 == 0 ? day is DayOfWeek.Monday or DayOfWeek.Thursday : day is DayOfWeek.Tuesday or DayOfWeek.Friday)
            : day == (DayOfWeek)(1 + supplier % 5);

        private void Reorder(DateOnly day, DateOnly today)
        {
            var due = _skus.Where(s => !s.OnOrder && !(s.StopReorderingNearEnd && day >= today.AddDays(-25))
                && (s.Stock <= 0 || (OrdersOn(s.Supplier, day.DayOfWeek)
                    && s.Stock <= Math.Max(s.ReorderPoint * 2, (decimal)(s.ExpectedDaily * ((s.Supplier < 6 ? 4 : 7) + 6)))))).ToList();
            // Now and then the other distributor is cheaper or has it in stock (the supplier price report compares them).
            foreach (var group in due.GroupBy(s => OrdersOn(s.AltSupplier, day.DayOfWeek) && _rng.NextDouble() < 0.3 ? s.AltSupplier : s.Supplier))
            {
                var orderTime = At(day, 17).AddMinutes(_rng.Next(0, 90));
                var lines = group.Select(s => (s, s.OrderQuantity, Math.Round(s.Cost * (group.Key == s.Supplier ? 1m : s.AltCostFactor), 2))).ToList();
                var order = NewOrder(group.Key, orderTime, lines);
                foreach (var s in group) s.OnOrder = true;
                _deliveries.Add(new PendingDelivery
                {
                    ArriveUtc = At(day.AddDays(_rng.Next(2, 4)), 9 + _rng.Next(0, 7)).AddMinutes(_rng.Next(0, 60)),
                    Order = order, Supplier = group.Key, Lines = lines.Select(l => (l.s, l.OrderQuantity, l.Item3)).ToList(),
                });
            }
        }

        private PurchaseOrder NewOrder(int supplier, DateTime orderTime, IEnumerable<(Sku Sku, decimal Quantity, decimal Cost)> lines)
        {
            var order = new PurchaseOrder
            {
                TenantId = _tenantId, Supplier = _suppliers[supplier],
                OrderNumber = $"PO-{LocalDate(orderTime):yyyyMMdd}-{Guid.NewGuid().ToString()[..4].ToUpperInvariant()}",
                Status = "OrderSent", OrderDate = orderTime, ExpectedDeliveryDate = orderTime.AddDays(3).Date,
                CreatedBy = _clerk, CreatedDate = orderTime,
                ApprovedBy = _owner, ApprovedDate = orderTime.AddHours(1.5), SentBy = _clerk, SentDate = orderTime.AddHours(15),
                Notes = "", IsActive = true,
            };
            foreach (var (sku, qty, cost) in lines)
            {
                order.Items.Add(new PurchaseOrderItem { TenantId = _tenantId, Product = sku.Entity, Quantity = qty, EstimatedUnitCost = cost, ReceivedQuantity = 0 });
            }
            _orders.Add(order);
            return order;
        }

        private void Receive(PendingDelivery delivery, bool expiringSoon)
        {
            var time = delivery.ArriveUtc;
            var shipment = new ShipmentArrival
            {
                TenantId = _tenantId, SyncId = Guid.NewGuid(), Supplier = _suppliers[delivery.Supplier], ShipmentArrivalStatusId = 2,
                ShipmentArrivalDate = time, ShipmentReceivedBy = _clerk, CreatedDate = time, CreatedBy = _clerk, LocationId = _branches[0].Id,
                Notes = "", Filenames = "", IsActive = true, PurchaseOrder = delivery.Order,
                TrackingNumber = $"DR-{_rng.Next(100000, 999999)}",
            };
            var complete = true;
            // One delivery in ten is short on one line (back-ordered at the distributor).
            var shortLine = !expiringSoon && delivery.Lines.Count > 1 && _rng.NextDouble() < 0.1 ? _rng.Next(delivery.Lines.Count) : -1;
            var lineNo = 0;
            foreach (var (sku, ordered, orderCost) in delivery.Lines)
            {
                var qty = ordered;
                if (lineNo++ == shortLine)
                {
                    qty = RoundTo(ordered * (decimal)(0.5 + _rng.NextDouble() * 0.3), sku);
                    complete = false;
                }
                if (qty <= 0) { complete = false; continue; }

                // Suppliers raise prices now and then; the shelf price follows.
                var cost = orderCost;
                if (!expiringSoon && _rng.NextDouble() < 0.08)
                {
                    var rise = 1.02m + (decimal)_rng.NextDouble() * 0.05m;
                    sku.Cost = Math.Round(sku.Cost * rise, 2);
                    sku.Price = RoundPrice(sku.Price * rise);
                    cost = Math.Round(cost * rise, 2);
                }

                var expiry = MedicineBatch.NoExpiry;
                if (sku.HasExpiry)
                {
                    expiry = time.AddDays(_rng.Next(300, 1100)).Date;
                    if (expiringSoon && sku.ExpectedDaily < 1.2 && _rng.NextDouble() < 0.25)
                    {
                        expiry = _nowUtc.AddDays(_rng.Next(-60, 75)).Date; // expires in the period, or soon
                    }
                }
                sku.Batches.Add(new MedicineBatch
                {
                    TenantId = _tenantId, Product = sku.Entity,
                    BatchNumber = $"{(char)('A' + _rng.Next(0, 26))}{(char)('A' + _rng.Next(0, 26))}{_batchSerial++}",
                    ExpiryDate = expiry, ReceivedDate = time, UnitCost = cost, UnitSalePrice = sku.Price,
                    InitialQuantity = qty, RemainingQuantity = qty, IsActive = true,
                });
                shipment.ShipmentArrivalItems.Add(new ShipmentArrivalItem { TenantId = _tenantId, Product = sku.Entity, ItemCount = qty, CostPrice = cost, SalesPrice = sku.Price });
                var orderItem = delivery.Order.Items.First(i => i.Product == sku.Entity);
                orderItem.ReceivedQuantity = (orderItem.ReceivedQuantity ?? 0) + qty;
                sku.Stock += qty;
                sku.OnOrder = false;
            }
            foreach (var (sku, _, _) in delivery.Lines) sku.OnOrder = false;
            delivery.Order.Status = complete ? "ReceivedComplete" : "ReceivedIncomplete";
            delivery.Order.UpdatedDate = time;
            _shipments.Add(shipment);
        }

        // ------------------------------------------------------------------ saving

        private void SaveSimulation()
        {
            foreach (var sku in _skus) _db.AddRange(sku.Batches);
            _db.AddRange(_orders);
            _db.AddRange(_shipments);
            _db.AddRange(_invoices);
            _db.AddRange(_adjustments);
        }

        private void SaveRefundsAndCounts()
        {
            foreach (var group in _refunds.GroupBy(r => r.Pending.Invoice))
            {
                foreach (var record in group)
                {
                    var p = record.Pending;
                    var header = new InvoiceRefund
                    {
                        TenantId = _tenantId, RefundNumber = $"REF-{p.AtUtc:yyyyMMddHHmmssfff}", DateRefunded = p.AtUtc, RefundedByUserId = p.By,
                        InvoiceId = p.Invoice.Id, CreatedDate = p.AtUtc, CreatedBy = p.By, Notes = p.Reason, IsActive = true,
                    };
                    var line = new InvoiceItemRefund
                    {
                        TenantId = _tenantId, InvoiceItemId = p.Item.Id, InvoiceId = p.Invoice.Id, DateRefunded = p.AtUtc, Quantity = p.Quantity,
                        Remarks = p.Reason, ProductId = p.Sku.Entity.Id, RefundReason = _refundReasons[p.Reason], WasRestocked = p.Restock,
                    };
                    header.InvoiceItemRefunds.Add(line);
                    _db.Add(header);
                    if (record.RestockAdjustment != null)
                    {
                        record.RestockAdjustment.InvoiceItemRefund = line;
                        _db.Add(record.RestockAdjustment);
                    }
                }
                var invoice = group.Key;
                invoice.HasRefund = true;
                var refunded = group.GroupBy(r => r.Pending.Item).ToDictionary(g => g.Key, g => g.Sum(r => r.Pending.Quantity));
                if (invoice.InvoiceItems.All(i => refunded.TryGetValue(i, out var q) && q >= i.Quantity))
                {
                    invoice.StatusId = (int)StatusCollection.InvoiceStatus.Refunded;
                }
            }

            foreach (var (line, adjustment) in _countLines)
            {
                line.ProductId = _countSkus[line].Entity.Id;
                line.AdjustmentId = adjustment?.Id;
            }
            _db.AddRange(_sheets);
        }

        private void FinishProducts()
        {
            foreach (var sku in _skus)
            {
                sku.Entity.CurrentStock = Math.Max(0, sku.Stock);
                var active = sku.Batches.Where(b => b.RemainingQuantity > 0).OrderBy(b => b.ReceivedDate).FirstOrDefault()
                    ?? sku.Batches.OrderBy(b => b.ReceivedDate).LastOrDefault();
                if (active != null)
                {
                    sku.Entity.CurrentCostPrice = active.UnitCost;
                    sku.Entity.CurrentSalePrice = active.UnitSalePrice;
                }
                sku.Entity.UpdatedDate = _nowUtc;
            }
        }

        // ------------------------------------------------------------------ helpers

        private Sku PickSku()
        {
            var total = _skus.Sum(s => s.PickWeight);
            var roll = _rng.NextDouble() * total;
            foreach (var sku in _skus)
            {
                roll -= sku.PickWeight;
                if (roll <= 0) return sku;
            }
            return _skus[^1];
        }

        private DateTime SaleTime(DateOnly day)
        {
            // Store hours 8:00-21:00 Manila; busiest late morning and after office hours.
            var hours = new[] { 8, 9, 9, 10, 10, 10, 11, 11, 11, 12, 12, 13, 14, 15, 15, 16, 17, 17, 18, 18, 18, 19, 19, 20 };
            return At(day, Pick(hours)).AddMinutes(_rng.Next(0, 60)).AddSeconds(_rng.Next(0, 60)).AddMilliseconds(_rng.Next(0, 1000));
        }

        // Within store hours, the same day (if there's time left) or one of the next five.
        private DateTime RefundTime(DateTime sale)
        {
            var day = LocalDate(sale).AddDays(_rng.Next(0, 6));
            var time = At(day, 9 + _rng.Next(0, 11)).AddMinutes(_rng.Next(0, 60));
            return time > sale.AddHours(1) ? time : At(LocalDate(sale).AddDays(1), 10).AddMinutes(_rng.Next(0, 60));
        }

        private static DateTime At(DateOnly localDay, int localHour) =>
            DateTime.SpecifyKind(localDay.ToDateTime(new TimeOnly(0, 0)).AddHours(localHour) - Manila, DateTimeKind.Utc);

        private static DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(utc + Manila);

        private static decimal LineTotal(InvoiceItem i) => i.CustomTotalPrice ?? i.SalePrice * i.Quantity;

        private static decimal RoundPrice(decimal price) =>
            price < 20 ? Math.Round(price * 4, MidpointRounding.AwayFromZero) / 4 : Math.Round(price, 0, MidpointRounding.AwayFromZero);

        private static decimal RoundTo(decimal qty, Sku sku) => sku.SoldByPiece ? Math.Round(qty / 10m) * 10m : Math.Round(qty);

        private T Pick<T>(IReadOnlyList<T> items) => items[_rng.Next(items.Count)];

        private static string Ean13(string twelve)
        {
            var sum = 0;
            for (var i = 0; i < 12; i++) sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
            return twelve + ((10 - sum % 10) % 10).ToString(CultureInfo.InvariantCulture);
        }
    }
}
