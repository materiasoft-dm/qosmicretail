using Mercurius.Common;
using Mercurius.Repo.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Tests.Integration
{
    // The AddStaffProductPermissions migration: who may edit products, change prices, ask for stock changes and see costs afterwards.
    public class StaffProductPermissionsTests : IDisposable
    {
        private static readonly string[] Shipments = { P.SHIPMENT_CREATE, P.SHIPMENT_LIST, P.SHIPMENT_VIEW, P.SHIPMENT_EDIT, P.SHIPMENT_VIEW_COSTPRICE, P.SHIPMENT_VIEW_SALESPRICE };
        private static readonly string[] New = { P.PRODUCTS_EDIT_DETAILS, P.PRODUCTS_EDIT_PRICE, P.ADJUSTMENTS_REQUEST, P.ADJUSTMENTS_APPROVE, P.PRODUCTS_INDEX_SHOW_COST };

        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        private readonly MercuriusDbContext _context;
        private readonly IMigrator _migrator;
        private readonly string _before;
        private readonly string _added;

        public StaffProductPermissionsTests()
        {
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _migrator = _context.GetService<IMigrator>();
            var all = _context.Database.GetMigrations().ToList();
            _added = all.Single(m => m.EndsWith("_AddStaffProductPermissions"));
            _before = all[all.IndexOf(_added) - 1];
            _migrator.Migrate(_before);
        }

        public void Dispose()
        {
            _context.Dispose();
            _connection.Dispose();
        }

        private void Run(string sql) => _context.Database.ExecuteSqlRaw(sql);

        // DM's business (91) as it is on live, and another one (92) with a Staff role of its own.
        private void Seed(string ghen)
        {
            Run($"""
                INSERT INTO Tenants (Id, Name, IsActive, CreatedDate, VatRate, ShowVat, SignInName) VALUES (91, 'PNB', 1, '2026-01-01', '12', 1, 'pnbmexico'), (92, 'B', 1, '2026-01-01', '12', 1, 'other');
                INSERT INTO AspNetRoles (Id, Name, NormalizedName, TenantId) VALUES
                    ('a1', 'Administrator', 'ADMINISTRATOR', 91), ('o1', 'Store Owner', 'STORE OWNER', 91), ('s1', 'Staff', 'STAFF', 91),
                    ('a2', 'Administrator', 'ADMINISTRATOR', 92), ('s2', 'Staff', 'STAFF', 92);
                """);
            foreach (var (id, name, tenant) in new[] { ("u1", $@"pnbmexico\{ghen}", 91), ("u2", @"pnbmexico\airin", 91), ("u3", @"other\ghen", 92) })
            {
                _context.Database.ExecuteSql($"""
                    INSERT INTO AspNetUsers (Id, UserName, NormalizedUserName, TenantId, EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, IsActive, IsPlatformAdmin, MustChangePassword, PinFailedCount)
                    VALUES ({id}, {name}, {name.ToUpperInvariant()}, {tenant}, 0, 0, 0, 1, 0, 1, 0, 0, 0)
                    """);
                _context.Database.ExecuteSql($"INSERT INTO AspNetUserRoles (UserId, RoleId) VALUES ({id}, {(tenant == 91 ? "s1" : "s2")})");
            }
            foreach (var role in new[] { "s1", "s2" })
                foreach (var permission in Shipments.Append(P.NEWSALE_CREATE).Append(P.PRODUCTS_INDEX))
                    _context.Database.ExecuteSql($"INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue) VALUES ({role}, 'access.pages', {permission})");
        }

        private List<string> Permissions(string role) => _context.Database.SqlQueryRaw<string>("SELECT ClaimValue AS Value FROM AspNetRoleClaims WHERE RoleId = {0}", role).ToList().Order().ToList();
        private List<string> RolesOf(string user) =>
            _context.Database.SqlQueryRaw<string>("SELECT r.Name AS Value FROM AspNetUserRoles u JOIN AspNetRoles r ON r.Id = u.RoleId WHERE u.UserId = {0}", user).ToList().Order().ToList();
        private string? SeniorStaff => _context.Database.SqlQueryRaw<string>("SELECT Id AS Value FROM AspNetRoles WHERE Name = 'Senior Staff'").ToList().SingleOrDefault();

        [Fact]
        public void Ghen_GetsSeniorStaff_AndStaffLosesShipmentsInThatBusinessOnly()
        {
            Seed("Ghen");
            _migrator.Migrate(_added);

            foreach (var owner in new[] { "a1", "o1", "a2" }) Assert.Equal(New.Order(), Permissions(owner));
            Assert.Equal(new[] { P.NEWSALE_CREATE, P.PRODUCTS_INDEX }.Order(), Permissions("s1"));
            Assert.Equal(Shipments.Append(P.NEWSALE_CREATE).Append(P.PRODUCTS_INDEX).Order(), Permissions("s2"));
            // Everything Staff had, and the new ones; not approving.
            Assert.Equal(Shipments.Concat(New.Except([P.ADJUSTMENTS_APPROVE])).Append(P.NEWSALE_CREATE).Append(P.PRODUCTS_INDEX).Order(), Permissions(SeniorStaff!));

            Assert.Equal(new[] { "Senior Staff", "Staff" }, RolesOf("u1"));
            Assert.Equal(new[] { "Staff" }, RolesOf("u2"));
            Assert.Equal(new[] { "Staff" }, RolesOf("u3"));

            // And back.
            _migrator.Migrate(_before);
            Assert.Null(SeniorStaff);
            Assert.Equal(Shipments.Append(P.NEWSALE_CREATE).Append(P.PRODUCTS_INDEX).Order(), Permissions("s1"));
            Assert.Equal(new[] { "Staff" }, RolesOf("u1"));
        }

        [Fact]
        public void WithoutGhensAccount_StaffKeepsShipments()
        {
            Seed("somebody");
            _migrator.Migrate(_added);
            Assert.Equal(Shipments.Append(P.NEWSALE_CREATE).Append(P.PRODUCTS_INDEX).Order(), Permissions("s1"));
        }
    }
}
