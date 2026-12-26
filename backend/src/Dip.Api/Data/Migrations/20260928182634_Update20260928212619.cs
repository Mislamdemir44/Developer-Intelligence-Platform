using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dip.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Update20260928212619 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AutoAnalyzeHours",
                table: "Repositories",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RuleSettings",
                columns: table => new
                {
                    RuleId = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    SeverityOverride = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RuleSettings", x => x.RuleId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RuleSettings");

            migrationBuilder.DropColumn(
                name: "AutoAnalyzeHours",
                table: "Repositories");
        }
    }
}
