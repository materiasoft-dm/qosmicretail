using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddApiKeys : Migration
    {
        private const string Permission = "Configuration - Claude Connection";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ApiKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    KeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    LastCharacters = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                    CanChange = table.Column<bool>(type: "bit", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastUsedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RevokedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RevokedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiKeys", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_KeyHash",
                table: "ApiKeys",
                column: "KeyHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_TenantId",
                table: "ApiKeys",
                column: "TenantId");

            // Owners make these keys. The Administrator role gets it at startup, others on Settings → Roles.
            migrationBuilder.Sql($"""
                INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue)
                SELECT r.Id, 'access.pages', '{Permission}' FROM AspNetRoles r
                WHERE r.Name IN ('Administrator', 'Owner', 'Store Owner') AND NOT EXISTS (
                    SELECT 1 FROM AspNetRoleClaims c WHERE c.RoleId = r.Id AND c.ClaimType = 'access.pages' AND c.ClaimValue = '{Permission}')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DELETE FROM AspNetRoleClaims WHERE ClaimType = 'access.pages' AND ClaimValue = '{Permission}'");

            migrationBuilder.DropTable(
                name: "ApiKeys");
        }
    }
}
