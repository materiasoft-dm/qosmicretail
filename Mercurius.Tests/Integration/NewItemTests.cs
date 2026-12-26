using System;
using System.Collections.Generic;
using System.Linq;
using Mercurius.Common;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Loyverse;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Mercurius.Tests.Integration
{
    // Items added by name while ordering, and barcodes saved by scanning: who may. And which of the added ones a new Loyverse item is.
    public class NewItemTests
    {
        private static LoyverseSyncService.ProductRow Row(string name, string sku = "10001", string? barcode = null, bool active = true) =>
            new(Guid.NewGuid(), sku, name, barcode, null, 1, 2, null, 0, active, null);

        private static readonly List<LoyverseSyncService.LocalItem> AddedHere = new()
        {
            new(1, "Biogesic  500mg", "TEMP-AAAA", null),
            new(2, "Neozep", "NEO-1", null),
            new(3, "Something else", "S-3", "4800009"),
            new(4, "Twin", "TEMP-BBBB", null),
            new(5, "twin", "TEMP-CCCC", null)
        };

        [Theory]
        [InlineData("BIOGESIC 500mg ", "10001", null, true, 1)]     // temporary SKU, same name
        [InlineData("Biogesic 500mg", "10001", null, false, null)]  // deleted in Loyverse
        [InlineData("Biogesic", "10001", null, true, null)]
        [InlineData("Neozep", "10001", null, true, null)]           // its own SKU, a different one
        [InlineData("Neozep", "neo-1", null, true, 2)]
        [InlineData("Any name", "10001", "4800009", true, 3)]
        [InlineData("Twin", "10001", null, true, null)]             // could be either
        public void LoyverseItem_IsMatchedToTheOneAddedHere(string name, string sku, string? barcode, bool active, int? expected) =>
            Assert.Equal(expected, LoyverseSyncService.FindAddedHere(Row(name, sku, barcode, active), AddedHere)?.Id);

        [Theory]
        [InlineData("_AddOrderNewItemPermission", ModuleRegistry.Pages.PURCHASE_ORDERS_ADD_ITEM)]
        [InlineData("_AddSaveBarcodePermission", ModuleRegistry.Pages.PRODUCTS_SAVE_BARCODE)]
        public void Migration_GivesAdministratorsAndStaffThePermission(string migration, string permission)
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            using var context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(connection).Options, TestTenantContext.Instance);
            var migrator = context.GetService<IMigrator>();
            var all = context.Database.GetMigrations().ToList();
            var added = all.Single(m => m.EndsWith(migration));
            migrator.Migrate(all[all.IndexOf(added) - 1]);
            context.Database.ExecuteSqlRaw("""
                INSERT INTO Tenants (Id, Name, IsActive, CreatedDate, VatRate, ShowVat) VALUES (91, 'A', 1, '2026-01-01', '12', 1);
                INSERT INTO AspNetRoles (Id, Name, NormalizedName, TenantId) VALUES
                    ('a1', 'Administrator', 'ADMINISTRATOR', 91), ('s1', 'Staff', 'STAFF', 91), ('u1', 'User', 'USER', 91);
                """);

            migrator.Migrate(added);

            var granted = context.Database.SqlQueryRaw<string>("SELECT RoleId || ':' || ClaimValue AS Value FROM AspNetRoleClaims").ToList();
            Assert.Equal(new[] { "a1", "s1" }.Select(r => $"{r}:{permission}"), granted.Order());
        }
    }
}
