using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Neo.Heroes.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddWorldGuilds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NeoWorldGuilds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NeoWorldGuilds", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NeoWorldGuildMembers",
                columns: table => new
                {
                    CharacterId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    GuildId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Rank = table.Column<byte>(type: "tinyint", nullable: false),
                    Seq = table.Column<int>(type: "int", nullable: false),
                    JoinedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NeoWorldGuildMembers", x => x.CharacterId);
                    table.ForeignKey(
                        name: "FK_NeoWorldGuildMembers_NeoWorldGuilds_GuildId",
                        column: x => x.GuildId,
                        principalTable: "NeoWorldGuilds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldGuildMembers_GuildId",
                table: "NeoWorldGuildMembers",
                column: "GuildId");

            migrationBuilder.CreateIndex(
                name: "IX_NeoWorldGuilds_NormalizedName",
                table: "NeoWorldGuilds",
                column: "NormalizedName",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NeoWorldGuildMembers");

            migrationBuilder.DropTable(
                name: "NeoWorldGuilds");
        }
    }
}
