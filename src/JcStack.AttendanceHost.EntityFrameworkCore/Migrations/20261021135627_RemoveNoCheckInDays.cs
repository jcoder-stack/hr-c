using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class RemoveNoCheckInDays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Figures_NoCheckInDays",
                table: "AttEmployeePeriodSummaries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Figures_NoCheckInDays",
                table: "AttEmployeePeriodSummaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }
    }
}
