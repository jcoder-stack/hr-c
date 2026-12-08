using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_AttendanceGroupAbsenceLadder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EarlyLeaveAbsenceGraceMinutes",
                table: "AttAttendanceGroups",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EarlyLeaveAbsenceStepMinutes",
                table: "AttAttendanceGroups",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LateAbsenceGraceMinutes",
                table: "AttAttendanceGroups",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LateAbsenceStepMinutes",
                table: "AttAttendanceGroups",
                type: "integer",
                nullable: true);

            migrationBuilder.Sql("UPDATE \"AttAttendanceGroups\" SET \"LateAbsenceGraceMinutes\" = 30, \"LateAbsenceStepMinutes\" = 60, \"EarlyLeaveAbsenceGraceMinutes\" = 30, \"EarlyLeaveAbsenceStepMinutes\" = 60 WHERE \"LateAbsenceGraceMinutes\" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EarlyLeaveAbsenceGraceMinutes",
                table: "AttAttendanceGroups");

            migrationBuilder.DropColumn(
                name: "EarlyLeaveAbsenceStepMinutes",
                table: "AttAttendanceGroups");

            migrationBuilder.DropColumn(
                name: "LateAbsenceGraceMinutes",
                table: "AttAttendanceGroups");

            migrationBuilder.DropColumn(
                name: "LateAbsenceStepMinutes",
                table: "AttAttendanceGroups");
        }
    }
}
