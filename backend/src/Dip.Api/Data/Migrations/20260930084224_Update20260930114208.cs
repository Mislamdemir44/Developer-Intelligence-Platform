using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dip.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Update20260930114208 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccessTokenProtected",
                table: "Repositories",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiChurnedLines",
                table: "GitAuthorStats",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AiCodeLinesAdded",
                table: "GitAuthorStats",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ChurnedLines",
                table: "GitAuthorStats",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CodeLinesAdded",
                table: "GitAuthorStats",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "AiChurnRate",
                table: "Assessments",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ChurnRate",
                table: "Assessments",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "HumanChurnRate",
                table: "Assessments",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InsightsJson",
                table: "AnalysisRuns",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AccessTokenProtected",
                table: "Repositories");

            migrationBuilder.DropColumn(
                name: "AiChurnedLines",
                table: "GitAuthorStats");

            migrationBuilder.DropColumn(
                name: "AiCodeLinesAdded",
                table: "GitAuthorStats");

            migrationBuilder.DropColumn(
                name: "ChurnedLines",
                table: "GitAuthorStats");

            migrationBuilder.DropColumn(
                name: "CodeLinesAdded",
                table: "GitAuthorStats");

            migrationBuilder.DropColumn(
                name: "AiChurnRate",
                table: "Assessments");

            migrationBuilder.DropColumn(
                name: "ChurnRate",
                table: "Assessments");

            migrationBuilder.DropColumn(
                name: "HumanChurnRate",
                table: "Assessments");

            migrationBuilder.DropColumn(
                name: "InsightsJson",
                table: "AnalysisRuns");
        }
    }
}
