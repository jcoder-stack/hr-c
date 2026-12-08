using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_Inspection_IssueTypeCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExpiredIssues",
                table: "AttPeriodInspections");

            migrationBuilder.DropColumn(
                name: "OpenIssues",
                table: "AttPeriodInspections");

            migrationBuilder.AddColumn<string>(
                name: "IssueTypeCounts",
                table: "AttPeriodInspections",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IssueTypeCounts",
                table: "AttPeriodInspections");

            migrationBuilder.AddColumn<int>(
                name: "ExpiredIssues",
                table: "AttPeriodInspections",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "OpenIssues",
                table: "AttPeriodInspections",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }
    }
}
