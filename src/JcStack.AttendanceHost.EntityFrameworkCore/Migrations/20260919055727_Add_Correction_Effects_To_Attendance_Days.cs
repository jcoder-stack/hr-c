using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Add_Correction_Effects_To_Attendance_Days : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CorrectionId",
                table: "AttAttendanceDays",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasRawFigures",
                table: "AttAttendanceDays",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_AbsentMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_BusinessTripMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_EarlyLeaveMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_IssueFlags",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_LateMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_LeaveMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_OutingMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_PunchCount",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_ScheduledMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RawFigures_TotalWorkMinutes",
                table: "AttAttendanceDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CorrectionId",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "HasRawFigures",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_AbsentMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_BusinessTripMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_EarlyLeaveMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_IssueFlags",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_LateMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_LeaveMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_OutingMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_PunchCount",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_ScheduledMinutes",
                table: "AttAttendanceDays");

            migrationBuilder.DropColumn(
                name: "RawFigures_TotalWorkMinutes",
                table: "AttAttendanceDays");
        }
    }
}
