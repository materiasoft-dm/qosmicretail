using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddLoyverseStockSyncedUtc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "StockSyncedUtc",
                table: "IntegrationSettings",
                type: "datetime2",
                nullable: true);

            // Shops that already synced: their last sync read stock, so sales Loyverse received since
            // then are the ones the next sync should take out of stock (instead of adjusting for them).
            migrationBuilder.Sql("UPDATE IntegrationSettings SET StockSyncedUtc = LastSyncUtc WHERE Provider = 'Loyverse' AND LastSyncUtc IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StockSyncedUtc",
                table: "IntegrationSettings");
        }
    }
}
