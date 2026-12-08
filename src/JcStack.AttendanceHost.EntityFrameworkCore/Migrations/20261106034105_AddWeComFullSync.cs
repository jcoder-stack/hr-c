using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddWeComFullSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CoveredEmployees",
                table: "AttSyncRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PeriodCode",
                table: "AttSyncRuns",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RosterActiveEmployees",
                table: "AttSyncRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_AttSyncRuns_Source_PeriodCode",
                table: "AttSyncRuns",
                columns: new[] { "Source", "PeriodCode" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttSyncRuns_Source_PeriodCode",
                table: "AttSyncRuns");

            migrationBuilder.DropColumn(
                name: "CoveredEmployees",
                table: "AttSyncRuns");

            migrationBuilder.DropColumn(
                name: "PeriodCode",
                table: "AttSyncRuns");

            migrationBuilder.DropColumn(
                name: "RosterActiveEmployees",
                table: "AttSyncRuns");
        }
    }
}
