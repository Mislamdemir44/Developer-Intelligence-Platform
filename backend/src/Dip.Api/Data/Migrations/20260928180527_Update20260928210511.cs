using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dip.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Update20260928210511 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Bonus",
                table: "SkillAssessments",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "BreakdownJson",
                table: "SkillAssessments",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "Density",
                table: "SkillAssessments",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OpportunityLines",
                table: "SkillAssessments",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Bonus",
                table: "SkillAssessments");

            migrationBuilder.DropColumn(
                name: "BreakdownJson",
                table: "SkillAssessments");

            migrationBuilder.DropColumn(
                name: "Density",
                table: "SkillAssessments");

            migrationBuilder.DropColumn(
                name: "OpportunityLines",
                table: "SkillAssessments");
        }
    }
}
