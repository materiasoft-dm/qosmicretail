using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddUsualSuppliersAndAddedStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SupplierId",
                table: "Products",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SupplierId",
                table: "ProductCategories",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NotADelivery",
                table: "Adjustments",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ShipmentArrivalId",
                table: "Adjustments",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Products_SupplierId",
                table: "Products",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductCategories_SupplierId",
                table: "ProductCategories",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_Adjustments_ShipmentArrivalId",
                table: "Adjustments",
                column: "ShipmentArrivalId");

            migrationBuilder.AddForeignKey(
                name: "FK_Adjustments_ShipmentArrivals_ShipmentArrivalId",
                table: "Adjustments",
                column: "ShipmentArrivalId",
                principalTable: "ShipmentArrivals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ProductCategories_Suppliers_SupplierId",
                table: "ProductCategories",
                column: "SupplierId",
                principalTable: "Suppliers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Suppliers_SupplierId",
                table: "Products",
                column: "SupplierId",
                principalTable: "Suppliers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Adjustments_ShipmentArrivals_ShipmentArrivalId",
                table: "Adjustments");

            migrationBuilder.DropForeignKey(
                name: "FK_ProductCategories_Suppliers_SupplierId",
                table: "ProductCategories");

            migrationBuilder.DropForeignKey(
                name: "FK_Products_Suppliers_SupplierId",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Products_SupplierId",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_ProductCategories_SupplierId",
                table: "ProductCategories");

            migrationBuilder.DropIndex(
                name: "IX_Adjustments_ShipmentArrivalId",
                table: "Adjustments");

            migrationBuilder.DropColumn(
                name: "SupplierId",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "SupplierId",
                table: "ProductCategories");

            migrationBuilder.DropColumn(
                name: "NotADelivery",
                table: "Adjustments");

            migrationBuilder.DropColumn(
                name: "ShipmentArrivalId",
                table: "Adjustments");
        }
    }
}
