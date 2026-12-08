using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class LeaveHalfDayUnitAndStated : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PreferStatedWhenLonger",
                table: "AttRequestPolicies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Unit",
                table: "AttRequestPolicies",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "StatedPreferred",
                table: "AttAppliedRequests",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PreferStatedWhenLonger",
                table: "AttRequestPolicies");

            migrationBuilder.DropColumn(
                name: "Unit",
                table: "AttRequestPolicies");

            migrationBuilder.DropColumn(
                name: "StatedPreferred",
                table: "AttAppliedRequests");
        }
    }
}
