using Mercurius.Repo.Migrations.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class SeedNorvicReceiptNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Data only: Norvic Drugs' receipt wordings (see NorvicReceiptNames).
            foreach (var sql in NorvicReceiptNames.UpSql()) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in NorvicReceiptNames.DownSql()) migrationBuilder.Sql(sql);
        }
    }
}
