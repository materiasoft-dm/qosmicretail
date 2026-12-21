using Mercurius.Repo.Migrations.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mercurius.Repo.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddBadOrderAdjustmentReasons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Data only: B.O. / Expired / RTS stock-out reasons (see BadOrderAdjustmentReasons).
            foreach (var sql in BadOrderAdjustmentReasons.UpSql()) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in BadOrderAdjustmentReasons.DownSql()) migrationBuilder.Sql(sql);
        }
    }
}
