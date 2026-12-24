using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;

namespace Mercurius.Repo.Repositories
{
    /// <summary>
    /// EF Core / SQLite database context. Replaces LiteDbContext — inherits Identity's
    /// user/role/claim/login/token tables via IdentityDbContext, and adds one DbSet per
    /// business model.
    /// </summary>
    public class MercuriusDbContext : IdentityDbContext<MercuriusUser, MercuriusRole, string>
    {
        private readonly ICurrentTenantContext _currentTenantContext;

        public MercuriusDbContext(DbContextOptions<MercuriusDbContext> options, ICurrentTenantContext currentTenantContext) : base(options)
        {
            _currentTenantContext = currentTenantContext;
        }

        public DbSet<Tenant> Tenants => Set<Tenant>();
        public DbSet<Address> Addresses => Set<Address>();
        public DbSet<Adjustment> Adjustments => Set<Adjustment>();
        public DbSet<AdjustmentReason> AdjustmentReasons => Set<AdjustmentReason>();
        public DbSet<CategoryField> CategoryFields => Set<CategoryField>();
        public DbSet<ContactInformation> ContactInformations => Set<ContactInformation>();
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<CustomerContactInformation> CustomerContactInformations => Set<CustomerContactInformation>();
        public DbSet<DosageForm> DosageForms => Set<DosageForm>();
        public DbSet<Models.File> Files => Set<Models.File>();
        public DbSet<Invoice> Invoices => Set<Invoice>();
        public DbSet<InvoiceItem> InvoiceItems => Set<InvoiceItem>();
        public DbSet<InvoiceItemRefund> InvoiceItemRefunds => Set<InvoiceItemRefund>();
        public DbSet<InvoiceRefund> InvoiceRefunds => Set<InvoiceRefund>();
        public DbSet<InvoiceStatus> InvoiceStatuses => Set<InvoiceStatus>();
        public DbSet<Location> Locations => Set<Location>();
        public DbSet<LocationSetting> LocationSettings => Set<LocationSetting>();
        public DbSet<MedicineBatch> MedicineBatches => Set<MedicineBatch>();
        public DbSet<Product> Products => Set<Product>();
        public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
        public DbSet<ProductField> ProductFields => Set<ProductField>();
        public DbSet<Province> Provinces => Set<Province>();
        public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
        public DbSet<PurchaseOrderItem> PurchaseOrderItems => Set<PurchaseOrderItem>();
        public DbSet<RefundReason> RefundReasons => Set<RefundReason>();
        public DbSet<Discount> Discounts => Set<Discount>();
        public DbSet<ShipmentArrival> ShipmentArrivals => Set<ShipmentArrival>();
        public DbSet<ShipmentArrivalItem> ShipmentArrivalItems => Set<ShipmentArrivalItem>();
        public DbSet<ShipmentArrivalStatus> ShipmentArrivalStatuses => Set<ShipmentArrivalStatus>();
        public DbSet<Supplier> Suppliers => Set<Supplier>();
        public DbSet<UserCurrentLocation> UserCurrentLocations => Set<UserCurrentLocation>();
        public DbSet<UserDashboardLayout> UserDashboardLayouts => Set<UserDashboardLayout>();
        public DbSet<ZeroStockSaleAuditLog> ZeroStockSaleAuditLogs => Set<ZeroStockSaleAuditLog>();
        public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
        public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
        public DbSet<IntegrationSetting> IntegrationSettings => Set<IntegrationSetting>();
        public DbSet<ReceiptName> ReceiptNames => Set<ReceiptName>();
        public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
        public DbSet<StockCountSheet> StockCountSheets => Set<StockCountSheet>();
        public DbSet<StockCount> StockCounts => Set<StockCount>();
        public DbSet<StockChange> StockChanges => Set<StockChange>();
        public DbSet<NotificationDevice> NotificationDevices => Set<NotificationDevice>();
        public DbSet<GCashEntry> GCashEntries => Set<GCashEntry>();
        public DbSet<GCashFeeBracket> GCashFeeBrackets => Set<GCashFeeBracket>();

        // Raises Version on every updated IVersioned row, so the UPDATE's "WHERE Version = <read>"
        // check (IVersioned) fails if anything else changed the row in the meantime. Done here, not in
        // an interceptor, so it applies to every context, tests included.
        private void BumpVersions()
        {
            ChangeTracker.DetectChanges();
            // New tenant rows that nobody stamped (a child added through its parent's collection
            // never goes through EfRepository.AddAsync) take the current tenant, so they can't land
            // as TenantId 0, which the query filter would hide from everyone.
            var tenantId = _currentTenantContext.TenantId;
            if (tenantId > 0)
            {
                foreach (var entry in ChangeTracker.Entries<ITenantScoped>())
                {
                    if (entry.State == EntityState.Added && entry.Entity.TenantId == 0) entry.Entity.TenantId = tenantId;
                }
            }
            foreach (var entry in ChangeTracker.Entries<IVersioned>())
            {
                if (entry.State == EntityState.Modified)
                {
                    entry.Entity.Version = entry.Property(nameof(IVersioned.Version)).OriginalValue is int original ? original + 1 : 1;
                }
            }
        }

        // The query filter stops one business reading another's rows, but a request could still send
        // another business's id (a product, customer, branch...) and have it stored as a reference.
        // Every new or changed reference from a tenant row to a tenant row is checked here, in one
        // query per referenced table, against the referencing row's own TenantId (so platform
        // tooling that creates rows for another tenant on purpose still works).
        private void CheckTenantReferences()
        {
            var wanted = new Dictionary<(Type Principal, string Key), List<(int Id, int Tenant, string Entity, string Reference)>>();
            var trackedTenants = new Dictionary<(Type, int), int>();
            foreach (var entry in ChangeTracker.Entries<ITenantScoped>())
            {
                if (entry.State == EntityState.Unchanged || entry.State == EntityState.Detached) continue;
                var keyProp = entry.Metadata.FindPrimaryKey()?.Properties;
                if (keyProp is { Count: 1 } && entry.Property(keyProp[0].Name).CurrentValue is int ownId && ownId > 0)
                {
                    trackedTenants[(entry.Metadata.ClrType, ownId)] = entry.Entity.TenantId;
                }
            }
            foreach (var entry in ChangeTracker.Entries<ITenantScoped>())
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
                var tenant = entry.Entity.TenantId;
                if (tenant <= 0) continue;
                foreach (var fk in entry.Metadata.GetForeignKeys())
                {
                    var principal = fk.PrincipalEntityType.ClrType;
                    if (!typeof(ITenantScoped).IsAssignableFrom(principal) || fk.Properties.Count != 1 || fk.PrincipalKey.Properties.Count != 1) continue;
                    var prop = entry.Property(fk.Properties[0].Name);
                    if (entry.State == EntityState.Modified && !prop.IsModified) continue;
                    if (prop.IsTemporary || prop.CurrentValue is not int id || id <= 0) continue;
                    if (trackedTenants.TryGetValue((principal, id), out var trackedTenant))
                    {
                        if (trackedTenant != tenant) throw new CrossTenantReferenceException(entry.Metadata.ClrType.Name, principal.Name);
                        continue;
                    }
                    var key = (principal, fk.PrincipalKey.Properties[0].Name);
                    if (!wanted.TryGetValue(key, out var list)) wanted[key] = list = new();
                    list.Add((id, tenant, entry.Metadata.ClrType.Name, principal.Name));
                }
            }
            foreach (var ((principal, keyName), refs) in wanted)
            {
                var ids = refs.Select(r => r.Id).Distinct().ToList();
                var owners = (Dictionary<int, int>)LoadTenantsMethod.MakeGenericMethod(principal).Invoke(this, new object[] { keyName, ids })!;
                foreach (var r in refs)
                {
                    // A missing row is left to the database's own foreign key check.
                    if (owners.TryGetValue(r.Id, out var owner) && owner != r.Tenant)
                    {
                        throw new CrossTenantReferenceException(r.Entity, r.Reference);
                    }
                }
            }
        }

        private static readonly MethodInfo LoadTenantsMethod =
            typeof(MercuriusDbContext).GetMethod(nameof(LoadTenants), BindingFlags.NonPublic | BindingFlags.Instance)!;

        private Dictionary<int, int> LoadTenants<TEntity>(string keyName, List<int> ids) where TEntity : class, ITenantScoped =>
            Set<TEntity>().IgnoreQueryFilters().AsNoTracking()
                .Where(e => ids.Contains(EF.Property<int>(e, keyName)))
                .Select(e => new { Id = EF.Property<int>(e, keyName), e.TenantId })
                .ToDictionary(x => x.Id, x => x.TenantId);

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            BumpVersions();
            CheckTenantReferences();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            BumpVersions();
            CheckTenantReferences();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // Mirrors LiteDbContext.EnsureCoreIndexes() 1:1.

            builder.Entity<Tenant>().HasIndex(t => t.SignInName).IsUnique();
            builder.Entity<Product>().HasIndex(p => p.ProductCode);
            builder.Entity<Product>().HasIndex(p => p.Name);
            builder.Entity<Product>().HasIndex(p => p.IsActive);
            builder.Entity<Product>().HasIndex(p => p.CurrentStock);
            builder.Entity<Product>().HasIndex(p => new { p.TenantId, p.SyncId }).IsUnique();
            // Not unique: products are tenant-scoped, and two tenants can legitimately stock the
            // same manufacturer barcode.
            builder.Entity<Product>().HasIndex(p => p.Barcode);

            // Unique per business, not system-wide: two businesses' Loyverse imports both have
            // receipt numbers like LV-1-1001, and the same Loyverse ids if a shop is connected to two.
            builder.Entity<Invoice>().HasIndex(i => new { i.TenantId, i.InvoiceNumber }).IsUnique();
            builder.Entity<Invoice>().HasIndex(i => i.CustomerId);
            builder.Entity<Invoice>().HasIndex(i => i.StatusId);
            builder.Entity<Invoice>().HasIndex(i => i.InvoiceDate);
            builder.Entity<Invoice>().HasIndex(i => new { i.TenantId, i.SyncId }).IsUnique();
            builder.Entity<ShipmentArrival>().HasIndex(s => new { s.TenantId, s.SyncId }).IsUnique();
            builder.Entity<IdempotencyRecord>().HasIndex(r => r.Key).IsUnique();
            builder.Entity<IdempotencyRecord>().HasIndex(r => r.CreatedUtc);
            builder.Entity<IntegrationSetting>().HasIndex(i => new { i.TenantId, i.Provider }).IsUnique();
            builder.Entity<ReceiptName>().HasIndex(r => new { r.TenantId, r.SupplierId, r.NormalizedText });
            builder.Entity<ApiKey>().HasIndex(k => k.KeyHash).IsUnique();
            builder.Entity<ApiKey>().HasIndex(k => k.TenantId);
            builder.Entity<StockCountSheet>().HasIndex(s => new { s.TenantId, s.Period }).IsUnique();
            builder.Entity<StockCount>().HasIndex(c => new { c.SheetId, c.ProductId }).IsUnique();
            builder.Entity<StockChange>().HasIndex(c => new { c.TenantId, c.Status });
            builder.Entity<NotificationDevice>().HasIndex(d => d.EndpointHash).IsUnique();
            builder.Entity<NotificationDevice>().HasIndex(d => d.TenantId);
            builder.Entity<GCashEntry>().HasIndex(e => new { e.TenantId, e.SyncId }).IsUnique();
            builder.Entity<GCashEntry>().HasIndex(e => new { e.TenantId, e.LocationId, e.EntryDate });

            builder.Entity<Customer>().HasIndex(c => c.FirstName);
            builder.Entity<Customer>().HasIndex(c => c.LastName);

            builder.Entity<InvoiceItem>().HasIndex(ii => ii.ProductId);
            builder.Entity<InvoiceItem>().HasIndex(ii => ii.InvoiceId);
            builder.Entity<InvoiceItem>().HasIndex(ii => ii.StatusId);
            builder.Entity<InvoiceItem>().HasIndex(ii => new { ii.TenantId, ii.SyncId }).IsUnique();
            builder.Entity<InvoiceItem>().HasIndex(ii => ii.MedicineBatchId);

            builder.Entity<MedicineBatch>().HasIndex(mb => new { mb.ProductId, mb.IsActive, mb.ReceivedDate });

            builder.Entity<MedicineBatch>().HasIndex(mb => mb.ProductId);
            builder.Entity<MedicineBatch>().HasIndex(mb => mb.ExpiryDate);
            builder.Entity<MedicineBatch>().HasIndex(mb => mb.BatchNumber);

            builder.Entity<CategoryField>().HasIndex(cf => cf.CategoryId);

            builder.Entity<DosageForm>().HasIndex(df => df.Name);

            builder.Entity<PurchaseOrder>().HasIndex(po => po.SupplierId);
            builder.Entity<PurchaseOrder>().HasIndex(po => po.Status);
            builder.Entity<PurchaseOrder>().HasIndex(po => po.OrderNumber);

            builder.Entity<PurchaseOrderItem>().HasIndex(poi => poi.PurchaseOrderId);
            builder.Entity<PurchaseOrderItem>().HasIndex(poi => poi.ProductId);

            builder.Entity<ShipmentArrival>().HasIndex(sa => sa.PurchaseOrderId);

            builder.Entity<ProductField>().HasIndex(pf => pf.ProductId);
            builder.Entity<ProductField>().HasIndex(pf => pf.CategoryFieldId);

            builder.Entity<ZeroStockSaleAuditLog>().HasIndex(z => z.ProductId);
            builder.Entity<ZeroStockSaleAuditLog>().HasIndex(z => z.InvoiceId);
            builder.Entity<ZeroStockSaleAuditLog>().HasIndex(z => z.SaleDate);

            // The Audit Trail page always filters by tenant and sorts newest-first.
            builder.Entity<AuditLog>().HasIndex(a => new { a.TenantId, a.TimestampUtc });
            builder.Entity<AuditLog>().HasIndex(a => a.UserId);
            builder.Entity<AuditLog>().HasIndex(a => new { a.EntityType, a.EntityId });
            builder.Entity<AuditLog>().HasIndex(a => a.CorrelationId);

            builder.Entity<InvoiceItemRefund>().HasIndex(r => r.InvoiceId);
            builder.Entity<InvoiceItemRefund>().HasIndex(r => r.InvoiceItemId);
            builder.Entity<InvoiceItemRefund>().HasIndex(r => r.InvoiceRefundId);
            builder.Entity<InvoiceItemRefund>().HasIndex(r => r.RefundReasonId);
            builder.Entity<InvoiceRefund>().HasIndex(r => r.InvoiceId);
            builder.Entity<Adjustment>().HasIndex(a => a.ProductId);
            builder.Entity<Adjustment>().HasIndex(a => a.ReasonId);
            builder.Entity<Adjustment>().HasIndex(a => a.InvoiceItemRefundId);

            // The models declare many optional text fields (Description, Note, ImageFilename,
            // etc.) as non-nullable `string` for convenience under <Nullable>enable</Nullable>,
            // without a [Required] attribute — Program.cs already disables ASP.NET Core's
            // implicit-required-from-non-nullable-reference-type behavior for the same reason
            // (see SuppressImplicitRequiredAttributeForNonNullableReferenceTypes). EF Core has
            // its own, separate convention that infers NOT NULL columns from that same C#
            // annotation; left alone it would enforce columns the app never intended to require.
            // Make the database layer follow the same "only actual [Required] is required" rule.
            foreach (var entityType in builder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType != typeof(string)) continue;
                    if (property.IsKey()) continue; // key properties (e.g. IdentityUser.Id) can't be nullable
                    var isExplicitlyRequired = property.PropertyInfo?.GetCustomAttributes(typeof(RequiredAttribute), true).Any() == true;
                    if (!isExplicitlyRequired)
                    {
                        property.IsNullable = true;
                    }
                }
            }

            // EF Core's convention cascade-deletes on every required (non-nullable) FK. SQL
            // Server refuses to create a schema where two such cascade paths could reach the
            // same table (e.g. deleting an InvoiceStatus would cascade to Invoice AND, via
            // Invoice's own cascade to InvoiceItem, plus InvoiceItem's own StatusId FK, reach
            // InvoiceItem twice) — "may cause cycles or multiple cascade paths". SQLite has no
            // such restriction, which is why this never surfaced there. Restricting deletes
            // globally also matches the business intent better anyway: deleting a lookup row
            // like an InvoiceStatus should never silently cascade-delete real invoices.
            foreach (var foreignKey in builder.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            {
                foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
            }

            // SQL Server requires an explicit precision/scale for decimal columns (SQLite is
            // untyped and never needed one). Without this, EF Core warns on every decimal
            // property and silently defaults to decimal(18,2) anyway — set it explicitly, with
            // scale 4 rather than 2, since CurrentStock/LowStockCount carry fractional pharmacy
            // quantities (e.g. 10.5 mL) that 2 decimal places would still handle, but this
            // leaves headroom without meaningfully changing storage size.
            foreach (var property in builder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
            {
                if (property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?))
                {
                    property.SetPrecision(18);
                    property.SetScale(4);
                }
            }

            // Optimistic concurrency for the rows several requests change at once (IVersioned).
            foreach (var entityType in builder.Model.GetEntityTypes())
            {
                if (typeof(IVersioned).IsAssignableFrom(entityType.ClrType))
                {
                    builder.Entity(entityType.ClrType).Property(nameof(IVersioned.Version)).IsConcurrencyToken();
                }
            }

            // Tenant isolation, applied once here rather than per-controller — see
            // MULTITENANCY_ARCHITECTURE.md §4.1. Every entity implementing ITenantScoped gets a
            // global query filter comparing its TenantId column against the current request's
            // tenant, resolved through _currentTenantContext (a captured instance field, so EF
            // re-evaluates it per query rather than baking a value into the cached model — the
            // standard pattern for a per-request value inside a query filter). This is the same
            // "loop over GetEntityTypes(), act generically via reflection" shape already used
            // above for the nullable-string, cascade-restrict, and decimal-precision conventions.
            foreach (var entityType in builder.Model.GetEntityTypes())
            {
                if (!typeof(ITenantScoped).IsAssignableFrom(entityType.ClrType)) continue;
                SetTenantQueryFilterMethod.MakeGenericMethod(entityType.ClrType).Invoke(this, new object[] { builder });
            }

            // Roles are per tenant (MercuriusRole). Identity's own unique index on NormalizedName
            // would stop two tenants both having an "Administrator", so uniqueness moves to
            // (TenantId, NormalizedName). The filter shows the current tenant's roles plus platform
            // roles (TenantId null), which is what keeps RoleManager.FindByNameAsync and
            // UserManager.AddToRoleAsync(user, "Administrator") inside one tenant. Sign-in and
            // seeding run before any tenant claim exists, so they pick the tenant explicitly
            // with ITenantScopeOverride.
            builder.Entity<MercuriusRole>(role =>
            {
                role.HasIndex(r => r.NormalizedName).HasDatabaseName("RoleNameIndex").IsUnique(false);
                role.HasIndex(r => new { r.TenantId, r.NormalizedName }).HasDatabaseName("RoleNameTenantIndex").IsUnique();
                role.HasQueryFilter(r => r.TenantId == null || r.TenantId == _currentTenantContext.TenantId);
            });
        }

        private static readonly MethodInfo SetTenantQueryFilterMethod =
            typeof(MercuriusDbContext).GetMethod(nameof(SetTenantQueryFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;

        private void SetTenantQueryFilter<TEntity>(ModelBuilder builder) where TEntity : class, ITenantScoped
        {
            builder.Entity<TEntity>().HasQueryFilter(e => e.TenantId == _currentTenantContext.TenantId);
        }
    }
}
