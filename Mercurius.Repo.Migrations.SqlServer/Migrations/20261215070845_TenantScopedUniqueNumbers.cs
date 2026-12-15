using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class TenantScopedUniqueNumbers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShipmentArrivals_SyncId",
                table: "ShipmentArrivals");

            migrationBuilder.DropIndex(
                name: "IX_Products_SyncId",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_InvoiceNumber",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_SyncId",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_SyncId",
                table: "InvoiceItems");

            migrationBuilder.CreateIndex(
                name: "IX_ShipmentArrivals_TenantId_SyncId",
                table: "ShipmentArrivals",
                columns: new[] { "TenantId", "SyncId" },
                unique: true,
                filter: "[SyncId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Products_TenantId_SyncId",
                table: "Products",
                columns: new[] { "TenantId", "SyncId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_TenantId_InvoiceNumber",
                table: "Invoices",
                columns: new[] { "TenantId", "InvoiceNumber" },
                unique: true,
                filter: "[InvoiceNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_TenantId_SyncId",
                table: "Invoices",
                columns: new[] { "TenantId", "SyncId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_TenantId_SyncId",
                table: "InvoiceItems",
                columns: new[] { "TenantId", "SyncId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShipmentArrivals_TenantId_SyncId",
                table: "ShipmentArrivals");

            migrationBuilder.DropIndex(
                name: "IX_Products_TenantId_SyncId",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_TenantId_InvoiceNumber",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_TenantId_SyncId",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_TenantId_SyncId",
                table: "InvoiceItems");

            migrationBuilder.CreateIndex(
                name: "IX_ShipmentArrivals_SyncId",
                table: "ShipmentArrivals",
                column: "SyncId",
                unique: true,
                filter: "[SyncId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Products_SyncId",
                table: "Products",
                column: "SyncId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_InvoiceNumber",
                table: "Invoices",
                column: "InvoiceNumber",
                unique: true,
                filter: "[InvoiceNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_SyncId",
                table: "Invoices",
                column: "SyncId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_SyncId",
                table: "InvoiceItems",
                column: "SyncId",
                unique: true);
        }
    }
}
