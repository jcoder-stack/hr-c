using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JcStack.AttendanceHost.Migrations
{
    /// <inheritdoc />
    public partial class TenantUniqueIndexes_NullsNotDistinct : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttUnboundAccounts_TenantId_Account",
                table: "AttUnboundAccounts");

            migrationBuilder.DropIndex(
                name: "IX_AttShifts_TenantId_Code",
                table: "AttShifts");

            migrationBuilder.DropIndex(
                name: "IX_AttScheduleOverrides_TenantId_Scope_TargetId_Date",
                table: "AttScheduleOverrides");

            migrationBuilder.DropIndex(
                name: "IX_AttRequestPolicies_TenantId_Kind_LeaveType",
                table: "AttRequestPolicies");

            migrationBuilder.DropIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind",
                table: "AttReconcileSnapshots");

            migrationBuilder.DropIndex(
                name: "IX_AttPunchRecords_TenantId_Source_ExternalRecordId",
                table: "AttPunchRecords");

            migrationBuilder.DropIndex(
                name: "IX_AttPeriodInspections_TenantId_PeriodCode",
                table: "AttPeriodInspections");

            migrationBuilder.DropIndex(
                name: "IX_AttPendingAccountRows_TenantId_Kind_Account_DedupeKey",
                table: "AttPendingAccountRows");

            migrationBuilder.DropIndex(
                name: "IX_AttOutingRequests_TenantId_ExternalRecordId",
                table: "AttOutingRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttOffScheduleReviews_TenantId_EmployeeId_Date",
                table: "AttOffScheduleReviews");

            migrationBuilder.DropIndex(
                name: "IX_AttMakeupRequests_TenantId_ExternalRecordId",
                table: "AttMakeupRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttLeaveRequests_TenantId_ExternalRecordId",
                table: "AttLeaveRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttHolidayCalendars_TenantId_Code_Year",
                table: "AttHolidayCalendars");

            migrationBuilder.DropIndex(
                name: "IX_AttHolidayCalendars_TenantId_Year",
                table: "AttHolidayCalendars");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeTags_TenantId_ExternalTagId",
                table: "AttEmployeeTags");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeTags_TenantId_Name",
                table: "AttEmployeeTags");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployees_TenantId_EmployeeNo",
                table: "AttEmployees");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeePeriodSummaries_TenantId_PeriodId_EmployeeId",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeExternalIds_TenantId_Provider_Value",
                table: "AttEmployeeExternalIds");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_EmployeeId_Date",
                table: "AttEmployeeDaySchedules");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeAssignments_TenantId_EmployeeId_Source_Effective~",
                table: "AttEmployeeAssignments");

            migrationBuilder.DropIndex(
                name: "IX_AttBusinessTripRequests_TenantId_ExternalRecordId",
                table: "AttBusinessTripRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttAttendanceGroups_TenantId_Code",
                table: "AttAttendanceGroups");

            migrationBuilder.DropIndex(
                name: "IX_AttAttendanceDays_TenantId_EmployeeId_Date",
                table: "AttAttendanceDays");

            migrationBuilder.CreateIndex(
                name: "IX_AttUnboundAccounts_TenantId_Account",
                table: "AttUnboundAccounts",
                columns: new[] { "TenantId", "Account" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttShifts_TenantId_Code",
                table: "AttShifts",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttScheduleOverrides_TenantId_Scope_TargetId_Date",
                table: "AttScheduleOverrides",
                columns: new[] { "TenantId", "Scope", "TargetId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttRequestPolicies_TenantId_Kind_LeaveType",
                table: "AttRequestPolicies",
                columns: new[] { "TenantId", "Kind", "LeaveType" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind",
                table: "AttReconcileSnapshots",
                columns: new[] { "TenantId", "PeriodCode", "Kind" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttPunchRecords_TenantId_Source_ExternalRecordId",
                table: "AttPunchRecords",
                columns: new[] { "TenantId", "Source", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttPeriodInspections_TenantId_PeriodCode",
                table: "AttPeriodInspections",
                columns: new[] { "TenantId", "PeriodCode" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttPendingAccountRows_TenantId_Kind_Account_DedupeKey",
                table: "AttPendingAccountRows",
                columns: new[] { "TenantId", "Kind", "Account", "DedupeKey" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttOutingRequests_TenantId_ExternalRecordId",
                table: "AttOutingRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttOffScheduleReviews_TenantId_EmployeeId_Date",
                table: "AttOffScheduleReviews",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttMakeupRequests_TenantId_ExternalRecordId",
                table: "AttMakeupRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttLeaveRequests_TenantId_ExternalRecordId",
                table: "AttLeaveRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttHolidayCalendars_TenantId_Code_Year",
                table: "AttHolidayCalendars",
                columns: new[] { "TenantId", "Code", "Year" },
                unique: true,
                filter: "\"IsActive\" = true AND \"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttHolidayCalendars_TenantId_Year",
                table: "AttHolidayCalendars",
                columns: new[] { "TenantId", "Year" },
                unique: true,
                filter: "\"IsDefault\" = true AND \"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeTags_TenantId_ExternalTagId",
                table: "AttEmployeeTags",
                columns: new[] { "TenantId", "ExternalTagId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"ExternalTagId\" IS NOT NULL")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeTags_TenantId_Name",
                table: "AttEmployeeTags",
                columns: new[] { "TenantId", "Name" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployees_TenantId_EmployeeNo",
                table: "AttEmployees",
                columns: new[] { "TenantId", "EmployeeNo" },
                unique: true,
                filter: "\"EmployeeNo\" IS NOT NULL AND \"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeePeriodSummaries_TenantId_PeriodId_EmployeeId",
                table: "AttEmployeePeriodSummaries",
                columns: new[] { "TenantId", "PeriodId", "EmployeeId" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeExternalIds_TenantId_Provider_Value",
                table: "AttEmployeeExternalIds",
                columns: new[] { "TenantId", "Provider", "Value" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_EmployeeId_Date",
                table: "AttEmployeeDaySchedules",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeAssignments_TenantId_EmployeeId_Source_Effective~",
                table: "AttEmployeeAssignments",
                columns: new[] { "TenantId", "EmployeeId", "Source", "EffectiveDate" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttBusinessTripRequests_TenantId_ExternalRecordId",
                table: "AttBusinessTripRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceGroups_TenantId_Code",
                table: "AttAttendanceGroups",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceDays_TenantId_EmployeeId_Date",
                table: "AttAttendanceDays",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttUnboundAccounts_TenantId_Account",
                table: "AttUnboundAccounts");

            migrationBuilder.DropIndex(
                name: "IX_AttShifts_TenantId_Code",
                table: "AttShifts");

            migrationBuilder.DropIndex(
                name: "IX_AttScheduleOverrides_TenantId_Scope_TargetId_Date",
                table: "AttScheduleOverrides");

            migrationBuilder.DropIndex(
                name: "IX_AttRequestPolicies_TenantId_Kind_LeaveType",
                table: "AttRequestPolicies");

            migrationBuilder.DropIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind",
                table: "AttReconcileSnapshots");

            migrationBuilder.DropIndex(
                name: "IX_AttPunchRecords_TenantId_Source_ExternalRecordId",
                table: "AttPunchRecords");

            migrationBuilder.DropIndex(
                name: "IX_AttPeriodInspections_TenantId_PeriodCode",
                table: "AttPeriodInspections");

            migrationBuilder.DropIndex(
                name: "IX_AttPendingAccountRows_TenantId_Kind_Account_DedupeKey",
                table: "AttPendingAccountRows");

            migrationBuilder.DropIndex(
                name: "IX_AttOutingRequests_TenantId_ExternalRecordId",
                table: "AttOutingRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttOffScheduleReviews_TenantId_EmployeeId_Date",
                table: "AttOffScheduleReviews");

            migrationBuilder.DropIndex(
                name: "IX_AttMakeupRequests_TenantId_ExternalRecordId",
                table: "AttMakeupRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttLeaveRequests_TenantId_ExternalRecordId",
                table: "AttLeaveRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttHolidayCalendars_TenantId_Code_Year",
                table: "AttHolidayCalendars");

            migrationBuilder.DropIndex(
                name: "IX_AttHolidayCalendars_TenantId_Year",
                table: "AttHolidayCalendars");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeTags_TenantId_ExternalTagId",
                table: "AttEmployeeTags");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeTags_TenantId_Name",
                table: "AttEmployeeTags");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployees_TenantId_EmployeeNo",
                table: "AttEmployees");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeePeriodSummaries_TenantId_PeriodId_EmployeeId",
                table: "AttEmployeePeriodSummaries");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeExternalIds_TenantId_Provider_Value",
                table: "AttEmployeeExternalIds");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_EmployeeId_Date",
                table: "AttEmployeeDaySchedules");

            migrationBuilder.DropIndex(
                name: "IX_AttEmployeeAssignments_TenantId_EmployeeId_Source_Effective~",
                table: "AttEmployeeAssignments");

            migrationBuilder.DropIndex(
                name: "IX_AttBusinessTripRequests_TenantId_ExternalRecordId",
                table: "AttBusinessTripRequests");

            migrationBuilder.DropIndex(
                name: "IX_AttAttendanceGroups_TenantId_Code",
                table: "AttAttendanceGroups");

            migrationBuilder.DropIndex(
                name: "IX_AttAttendanceDays_TenantId_EmployeeId_Date",
                table: "AttAttendanceDays");

            migrationBuilder.CreateIndex(
                name: "IX_AttUnboundAccounts_TenantId_Account",
                table: "AttUnboundAccounts",
                columns: new[] { "TenantId", "Account" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttShifts_TenantId_Code",
                table: "AttShifts",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttScheduleOverrides_TenantId_Scope_TargetId_Date",
                table: "AttScheduleOverrides",
                columns: new[] { "TenantId", "Scope", "TargetId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttRequestPolicies_TenantId_Kind_LeaveType",
                table: "AttRequestPolicies",
                columns: new[] { "TenantId", "Kind", "LeaveType" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttReconcileSnapshots_TenantId_PeriodCode_Kind",
                table: "AttReconcileSnapshots",
                columns: new[] { "TenantId", "PeriodCode", "Kind" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttPunchRecords_TenantId_Source_ExternalRecordId",
                table: "AttPunchRecords",
                columns: new[] { "TenantId", "Source", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttPeriodInspections_TenantId_PeriodCode",
                table: "AttPeriodInspections",
                columns: new[] { "TenantId", "PeriodCode" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttPendingAccountRows_TenantId_Kind_Account_DedupeKey",
                table: "AttPendingAccountRows",
                columns: new[] { "TenantId", "Kind", "Account", "DedupeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttOutingRequests_TenantId_ExternalRecordId",
                table: "AttOutingRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttOffScheduleReviews_TenantId_EmployeeId_Date",
                table: "AttOffScheduleReviews",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttMakeupRequests_TenantId_ExternalRecordId",
                table: "AttMakeupRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttLeaveRequests_TenantId_ExternalRecordId",
                table: "AttLeaveRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttHolidayCalendars_TenantId_Code_Year",
                table: "AttHolidayCalendars",
                columns: new[] { "TenantId", "Code", "Year" },
                unique: true,
                filter: "\"IsActive\" = true AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttHolidayCalendars_TenantId_Year",
                table: "AttHolidayCalendars",
                columns: new[] { "TenantId", "Year" },
                unique: true,
                filter: "\"IsDefault\" = true AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeTags_TenantId_ExternalTagId",
                table: "AttEmployeeTags",
                columns: new[] { "TenantId", "ExternalTagId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"ExternalTagId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeTags_TenantId_Name",
                table: "AttEmployeeTags",
                columns: new[] { "TenantId", "Name" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployees_TenantId_EmployeeNo",
                table: "AttEmployees",
                columns: new[] { "TenantId", "EmployeeNo" },
                unique: true,
                filter: "\"EmployeeNo\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeePeriodSummaries_TenantId_PeriodId_EmployeeId",
                table: "AttEmployeePeriodSummaries",
                columns: new[] { "TenantId", "PeriodId", "EmployeeId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeExternalIds_TenantId_Provider_Value",
                table: "AttEmployeeExternalIds",
                columns: new[] { "TenantId", "Provider", "Value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeDaySchedules_TenantId_EmployeeId_Date",
                table: "AttEmployeeDaySchedules",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttEmployeeAssignments_TenantId_EmployeeId_Source_Effective~",
                table: "AttEmployeeAssignments",
                columns: new[] { "TenantId", "EmployeeId", "Source", "EffectiveDate" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttBusinessTripRequests_TenantId_ExternalRecordId",
                table: "AttBusinessTripRequests",
                columns: new[] { "TenantId", "ExternalRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceGroups_TenantId_Code",
                table: "AttAttendanceGroups",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_AttAttendanceDays_TenantId_EmployeeId_Date",
                table: "AttAttendanceDays",
                columns: new[] { "TenantId", "EmployeeId", "Date" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }
    }
}
