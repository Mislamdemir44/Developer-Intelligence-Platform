using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dip.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Update20261008191657 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FilePath",
                table: "Recommendations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Line",
                table: "Recommendations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "Recommendations",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FilePath",
                table: "Recommendations");

            migrationBuilder.DropColumn(
                name: "Line",
                table: "Recommendations");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "Recommendations");
        }
    }
}
