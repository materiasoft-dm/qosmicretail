using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationsAndAutoSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AutoSyncMinutes",
                table: "IntegrationSettings",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastAttemptUtc",
                table: "IntegrationSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastError",
                table: "IntegrationSettings",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastFullSyncUtc",
                table: "IntegrationSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SyncedUntilUtc",
                table: "IntegrationSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NotificationDevices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TenantId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    SecurityStamp = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Endpoint = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    EndpointHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PublicKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Secret = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Site = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationDevices", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDevices_EndpointHash",
                table: "NotificationDevices",
                column: "EndpointHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDevices_TenantId",
                table: "NotificationDevices",
                column: "TenantId");

            // Shops already connected to Loyverse sync by themselves from now on (DM, 2026-12-24).
            migrationBuilder.Sql("UPDATE IntegrationSettings SET AutoSyncMinutes = 15 WHERE Provider = 'Loyverse' AND ProtectedToken IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NotificationDevices");

            migrationBuilder.DropColumn(
                name: "AutoSyncMinutes",
                table: "IntegrationSettings");

            migrationBuilder.DropColumn(
                name: "LastAttemptUtc",
                table: "IntegrationSettings");

            migrationBuilder.DropColumn(
                name: "LastError",
                table: "IntegrationSettings");

            migrationBuilder.DropColumn(
                name: "LastFullSyncUtc",
                table: "IntegrationSettings");

            migrationBuilder.DropColumn(
                name: "SyncedUntilUtc",
                table: "IntegrationSettings");
        }
    }
}
