using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_PayTypeAndWeekdayFigures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LaborEntity",
                table: "AttEmployees",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PayType",
                table: "AttEmployees",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Figures_WeekdayActualWorkDays",
                table: "AttEmployeePeriodSummaries",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "Figures_WeekdayScheduledDays",
                table: "AttEmployeePeriodSummaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "Figures_WeekdayTotalAttendanceDays",
                table: "AttEmployeePeriodSummaries",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "LaborEntity",
                table: "AttEmployeePeriodSummaries",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PayType",
                table: "AttEmployeePeriodSummaries",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LaborEntity",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "PayType",
                table: "AttEmployees");

            migrationBuilder.DropColumn(
                name: "Figures_WeekdayActualWorkDays",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropColumn(
                name: "Figures_WeekdayScheduledDays",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropColumn(
                name: "Figures_WeekdayTotalAttendanceDays",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropColumn(
                name: "LaborEntity",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropColumn(
                name: "PayType",
                table: "AttEmployeePeriodSummaries");
        }
    }
}
