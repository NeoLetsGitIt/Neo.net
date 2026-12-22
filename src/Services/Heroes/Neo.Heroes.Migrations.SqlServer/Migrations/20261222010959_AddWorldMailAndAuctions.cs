using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Neo.Heroes.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddWorldMailAndAuctions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NeoWorldAuctions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    SellerId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SellerUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    SellerName = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ItemCount = table.Column<long>(type: "bigint", nullable: false),
                    Price = table.Column<long>(type: "bigint", nullable: false),
                    Buyout = table.Column<long>(type: "bigint", nullable: false),
                    BidderId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    BidderName = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Bids = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NeoWorldAuctions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NeoWorldMails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecipientId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RecipientName = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Kind = table.Column<byte>(type: "tinyint", nullable: false),
                    SenderId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SenderName = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Gold = table.Column<long>(type: "bigint", nullable: false),
                    Items = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    HasAttachments = table.Column<bool>(type: "bit", nullable: false),
                    IsRead = table.Column<bool>(type: "bit", nullable: false),
                    AboutCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    AboutCount = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NeoWorldMails", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldAuctions_BidderId_Status",
                table: "NeoWorldAuctions",
                columns: new[] { "BidderId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldAuctions_SellerId_Status",
                table: "NeoWorldAuctions",
                columns: new[] { "SellerId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldAuctions_Status_ExpiresAtUtc",
                table: "NeoWorldAuctions",
                columns: new[] { "Status", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldAuctions_Status_ItemCode_Price",
                table: "NeoWorldAuctions",
                columns: new[] { "Status", "ItemCode", "Price" });

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldMails_ExpiresAtUtc",
                table: "NeoWorldMails",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldMails_RecipientId_CreatedAtUtc",
                table: "NeoWorldMails",
                columns: new[] { "RecipientId", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NeoWorldAuctions");

            migrationBuilder.DropTable(
                name: "NeoWorldMails");
        }
    }
}
