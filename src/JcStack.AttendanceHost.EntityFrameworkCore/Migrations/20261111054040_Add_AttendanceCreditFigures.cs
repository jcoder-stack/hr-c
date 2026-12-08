using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_AttendanceCreditFigures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Figures_CreditedLeaveDays",
                table: "AttEmployeePeriodSummaries",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "Figures_PublicHolidayDays",
                table: "AttEmployeePeriodSummaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Figures_CreditedLeaveDays",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropColumn(
                name: "Figures_PublicHolidayDays",
                table: "AttEmployeePeriodSummaries");
        }
    }
}
