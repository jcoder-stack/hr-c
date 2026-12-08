using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class OvertimeHours : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "AfterCheckoutFloor",
                table: "AttShifts",
                newName: "OvertimeStartTime");

            // 旧列按「下班后多久起算」的含义填写，与新的加班起算时刻不是一回事，不能沿用
            migrationBuilder.Sql("UPDATE \"AttShifts\" SET \"OvertimeStartTime\" = NULL");

            migrationBuilder.AddColumn<bool>(
                name: "OvertimeEnabled",
                table: "AttAttendanceGroups",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Figures_OvertimeMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_OvertimeMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OvertimeEnabled",
                table: "AttAttendanceGroups");

            migrationBuilder.DropColumn(
                name: "Figures_OvertimeMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_OvertimeMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.RenameColumn(
                name: "OvertimeStartTime",
                table: "AttShifts",
                newName: "AfterCheckoutFloor");
        }
    }
}
