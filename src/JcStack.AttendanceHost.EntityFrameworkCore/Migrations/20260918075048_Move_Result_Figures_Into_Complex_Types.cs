using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class Move_Result_Figures_Into_Complex_Types : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // IssueFlags 进了复杂类型，EF Core 10 的 HasIndex 只接受实体自身的属性，这条索引因此从模型里消失，
            // 生成器随之给出了 DropIndex/CreateIndex。这里删掉这两条：PostgreSQL 的索引跟着列改名走，
            // 保留原索引既不丢数据也不丢异常查询的性能。

            migrationBuilder.RenameColumn(
                name: "TotalWorkMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_TotalWorkMinutes");

            migrationBuilder.RenameColumn(
                name: "ScheduledDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_ScheduledDays");

            migrationBuilder.RenameColumn(
                name: "OvertimeMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_OvertimeMinutes");

            migrationBuilder.RenameColumn(
                name: "OutingMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_OutingMinutes");

            migrationBuilder.RenameColumn(
                name: "OutingDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_OutingDays");

            migrationBuilder.RenameColumn(
                name: "MissingCheckOutCount",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_MissingCheckOutCount");

            migrationBuilder.RenameColumn(
                name: "MissingCheckInCount",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_MissingCheckInCount");

            migrationBuilder.RenameColumn(
                name: "LeaveMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_LeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "LeaveDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_LeaveDays");

            migrationBuilder.RenameColumn(
                name: "LateMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_LateMinutes");

            migrationBuilder.RenameColumn(
                name: "LateCount",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_LateCount");

            migrationBuilder.RenameColumn(
                name: "IssueDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_IssueDays");

            migrationBuilder.RenameColumn(
                name: "EarlyLeaveMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_EarlyLeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "EarlyLeaveCount",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_EarlyLeaveCount");

            migrationBuilder.RenameColumn(
                name: "CalculatedDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_CalculatedDays");

            migrationBuilder.RenameColumn(
                name: "BusinessTripMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_BusinessTripMinutes");

            migrationBuilder.RenameColumn(
                name: "BusinessTripDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_BusinessTripDays");

            migrationBuilder.RenameColumn(
                name: "ActualWorkDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_ActualWorkDays");

            migrationBuilder.RenameColumn(
                name: "AbsentMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_AbsentMinutes");

            migrationBuilder.RenameColumn(
                name: "AbsentDays",
                table: "AttEmployeePeriodSummaries",
                newName: "Figures_AbsentDays");

            migrationBuilder.RenameColumn(
                name: "TotalWorkMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_TotalWorkMinutes");

            migrationBuilder.RenameColumn(
                name: "ScheduledMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_ScheduledMinutes");

            migrationBuilder.RenameColumn(
                name: "PunchCount",
                table: "AttAttendanceDays",
                newName: "Figures_PunchCount");

            migrationBuilder.RenameColumn(
                name: "OutingMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_OutingMinutes");

            migrationBuilder.RenameColumn(
                name: "LeaveMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_LeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "LateMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_LateMinutes");

            migrationBuilder.RenameColumn(
                name: "IssueFlags",
                table: "AttAttendanceDays",
                newName: "Figures_IssueFlags");

            migrationBuilder.RenameColumn(
                name: "EarlyLeaveMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_EarlyLeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "BusinessTripMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_BusinessTripMinutes");

            migrationBuilder.RenameColumn(
                name: "AbsentMinutes",
                table: "AttAttendanceDays",
                newName: "Figures_AbsentMinutes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "Figures_TotalWorkMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "TotalWorkMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_ScheduledDays",
                table: "AttEmployeePeriodSummaries",
                newName: "ScheduledDays");

            migrationBuilder.RenameColumn(
                name: "Figures_OvertimeMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "OvertimeMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_OutingMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "OutingMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_OutingDays",
                table: "AttEmployeePeriodSummaries",
                newName: "OutingDays");

            migrationBuilder.RenameColumn(
                name: "Figures_MissingCheckOutCount",
                table: "AttEmployeePeriodSummaries",
                newName: "MissingCheckOutCount");

            migrationBuilder.RenameColumn(
                name: "Figures_MissingCheckInCount",
                table: "AttEmployeePeriodSummaries",
                newName: "MissingCheckInCount");

            migrationBuilder.RenameColumn(
                name: "Figures_LeaveMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "LeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_LeaveDays",
                table: "AttEmployeePeriodSummaries",
                newName: "LeaveDays");

            migrationBuilder.RenameColumn(
                name: "Figures_LateMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "LateMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_LateCount",
                table: "AttEmployeePeriodSummaries",
                newName: "LateCount");

            migrationBuilder.RenameColumn(
                name: "Figures_IssueDays",
                table: "AttEmployeePeriodSummaries",
                newName: "IssueDays");

            migrationBuilder.RenameColumn(
                name: "Figures_EarlyLeaveMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "EarlyLeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_EarlyLeaveCount",
                table: "AttEmployeePeriodSummaries",
                newName: "EarlyLeaveCount");

            migrationBuilder.RenameColumn(
                name: "Figures_CalculatedDays",
                table: "AttEmployeePeriodSummaries",
                newName: "CalculatedDays");

            migrationBuilder.RenameColumn(
                name: "Figures_BusinessTripMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "BusinessTripMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_BusinessTripDays",
                table: "AttEmployeePeriodSummaries",
                newName: "BusinessTripDays");

            migrationBuilder.RenameColumn(
                name: "Figures_ActualWorkDays",
                table: "AttEmployeePeriodSummaries",
                newName: "ActualWorkDays");

            migrationBuilder.RenameColumn(
                name: "Figures_AbsentMinutes",
                table: "AttEmployeePeriodSummaries",
                newName: "AbsentMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_AbsentDays",
                table: "AttEmployeePeriodSummaries",
                newName: "AbsentDays");

            migrationBuilder.RenameColumn(
                name: "Figures_TotalWorkMinutes",
                table: "AttAttendanceDays",
                newName: "TotalWorkMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_ScheduledMinutes",
                table: "AttAttendanceDays",
                newName: "ScheduledMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_PunchCount",
                table: "AttAttendanceDays",
                newName: "PunchCount");

            migrationBuilder.RenameColumn(
                name: "Figures_OutingMinutes",
                table: "AttAttendanceDays",
                newName: "OutingMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_LeaveMinutes",
                table: "AttAttendanceDays",
                newName: "LeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_LateMinutes",
                table: "AttAttendanceDays",
                newName: "LateMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_IssueFlags",
                table: "AttAttendanceDays",
                newName: "IssueFlags");

            migrationBuilder.RenameColumn(
                name: "Figures_EarlyLeaveMinutes",
                table: "AttAttendanceDays",
                newName: "EarlyLeaveMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_BusinessTripMinutes",
                table: "AttAttendanceDays",
                newName: "BusinessTripMinutes");

            migrationBuilder.RenameColumn(
                name: "Figures_AbsentMinutes",
                table: "AttAttendanceDays",
                newName: "AbsentMinutes");
        }
    }
}
