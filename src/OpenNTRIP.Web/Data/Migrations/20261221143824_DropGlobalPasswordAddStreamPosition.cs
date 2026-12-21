using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNTRIP.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class DropGlobalPasswordAddStreamPosition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Settings");

            migrationBuilder.AddColumn<bool>(
                name: "UseStreamPosition",
                table: "MountPoints",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UseStreamPosition",
                table: "MountPoints");

            migrationBuilder.CreateTable(
                name: "Settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    DefaultPasswordHash = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Settings", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "Settings",
                columns: new[] { "Id", "DefaultPasswordHash" },
                values: new object[] { 1, null });
        }
    }
}
