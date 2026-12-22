using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddGCash : Migration
    {
        private static readonly string[] Permissions =
        {
            "GCash", "GCash - Manage", "GCash - Set starting amount", "GCash - Withdrawals and top-ups", "Cash Drawer - Withdrawals"
        };

        // Staff open the page, count, and record cash they take from the drawer to the bank.
        private static readonly string[] StaffPermissions = { "GCash", "Cash Drawer - Withdrawals" };

        private static void Grant(MigrationBuilder migrationBuilder, string roleNames, string[] permissions)
        {
            foreach (var permission in permissions)
                migrationBuilder.Sql($"""
                    INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue)
                    SELECT r.Id, 'access.pages', '{permission}' FROM AspNetRoles r
                    WHERE r.Name IN ({roleNames}) AND NOT EXISTS (
                        SELECT 1 FROM AspNetRoleClaims c WHERE c.RoleId = r.Id AND c.ClaimType = 'access.pages' AND c.ClaimValue = '{permission}')
                    """);
        }

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GCashKind",
                table: "Products",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "GCashAmount",
                table: "Invoices",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GCashEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    SyncId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LocationId = table.Column<int>(type: "int", nullable: false),
                    Account = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    FromOther = table.Column<bool>(type: "bit", nullable: false),
                    EntryDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CancelledBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CancelledDate = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GCashEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GCashFeeBrackets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    UpTo = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    Fee = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GCashFeeBrackets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GCashEntries_TenantId_LocationId_EntryDate",
                table: "GCashEntries",
                columns: new[] { "TenantId", "LocationId", "EntryDate" });

            migrationBuilder.CreateIndex(
                name: "IX_GCashEntries_TenantId_SyncId",
                table: "GCashEntries",
                columns: new[] { "TenantId", "SyncId" },
                unique: true);

            // The page's permissions, in every business that has these roles. Other roles are granted them on Settings → Roles.
            Grant(migrationBuilder, "'Administrator', 'Owner', 'Store Owner'", Permissions);
            Grant(migrationBuilder, "'Staff'", StaffPermissions);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var permission in Permissions)
                migrationBuilder.Sql($"DELETE FROM AspNetRoleClaims WHERE ClaimType = 'access.pages' AND ClaimValue = '{permission}'");

            migrationBuilder.DropTable(
                name: "GCashEntries");

            migrationBuilder.DropTable(
                name: "GCashFeeBrackets");

            migrationBuilder.DropColumn(
                name: "GCashKind",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "GCashAmount",
                table: "Invoices");
        }
    }
}
