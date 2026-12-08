using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class LeaveDurationComparison : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PreferStatedWhenLonger",
                table: "AttRequestPolicies");

            migrationBuilder.AddColumn<int>(
                name: "SystemMinutes",
                table: "AttAppliedRequests",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SystemMinutes",
                table: "AttAppliedRequests");

            migrationBuilder.AddColumn<bool>(
                name: "PreferStatedWhenLonger",
                table: "AttRequestPolicies",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }
    }
}
