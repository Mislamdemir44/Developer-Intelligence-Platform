using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dip.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Update20261014174827 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AnonymizeAuthors",
                table: "Repositories",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AnonymizeAuthors",
                table: "Repositories");
        }
    }
}
