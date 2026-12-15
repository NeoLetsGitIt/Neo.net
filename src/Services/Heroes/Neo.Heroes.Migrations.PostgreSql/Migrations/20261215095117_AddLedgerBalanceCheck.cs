using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Neo.Heroes.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class AddLedgerBalanceCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_NeoAssetBalances_Amount_NonNegative",
                table: "NeoAssetBalances",
                sql: "\"Amount\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_NeoAssetBalances_Amount_NonNegative",
                table: "NeoAssetBalances");
        }
    }
}
