using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class GrantShipmentDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // These did nothing before shipments could be opened, so an owner's role may be without them. Other roles: Settings → Roles.
            foreach (var permission in new[] { "Shipment View", "Shipment - View Cost Price Columns", "Shipment - View Sales Price Columns" })
            {
                migrationBuilder.Sql($"""
                    INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue)
                    SELECT r.Id, 'access.pages', '{permission}' FROM AspNetRoles r
                    WHERE r.Name IN ('Administrator', 'Owner', 'Store Owner') AND NOT EXISTS (
                        SELECT 1 FROM AspNetRoleClaims c WHERE c.RoleId = r.Id AND c.ClaimType = 'access.pages' AND c.ClaimValue = '{permission}')
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing: a role may have had them before, or got them by hand.
        }
    }
}
