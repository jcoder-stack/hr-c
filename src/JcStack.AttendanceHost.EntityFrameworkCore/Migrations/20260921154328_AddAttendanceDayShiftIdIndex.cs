using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class AddAttendanceDayShiftIdIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceDays_TenantId_ShiftId_Date",
                table: "AttAttendanceDays",
                columns: new[] { "TenantId", "ShiftId", "Date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttAttendanceDays_TenantId_ShiftId_Date",
                table: "AttAttendanceDays");
        }
    }
}
