using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderNewItemPermission : Migration
    {
        private const string Permission = "Purchase Order Add New Item";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Lets Staff add an item nobody knows yet to an order. Other roles are granted it on Settings → Roles.
            migrationBuilder.Sql($"""
                INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue)
                SELECT r.Id, 'access.pages', '{Permission}' FROM AspNetRoles r
                WHERE r.Name IN ('Administrator', 'Owner', 'Store Owner', 'Staff') AND NOT EXISTS (
                    SELECT 1 FROM AspNetRoleClaims c WHERE c.RoleId = r.Id AND c.ClaimType = 'access.pages' AND c.ClaimValue = '{Permission}')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DELETE FROM AspNetRoleClaims WHERE ClaimType = 'access.pages' AND ClaimValue = '{Permission}'");
        }
    }
}
