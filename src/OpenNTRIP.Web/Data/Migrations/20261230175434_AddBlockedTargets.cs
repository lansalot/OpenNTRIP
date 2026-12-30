using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNTRIP.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBlockedTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BlockedTargets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Target = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Asn = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    AsnName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    BlockedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlockedTargets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BlockedTargets_Target",
                table: "BlockedTargets",
                column: "Target",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BlockedTargets");
        }
    }
}
