using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNTRIP.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBlockedTargetAsnName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AsnName",
                table: "BlockedTargets",
                type: "TEXT",
                maxLength: 256,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AsnName",
                table: "BlockedTargets");
        }
    }
}
