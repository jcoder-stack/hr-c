using JcStack.Attendance.McpKeys;
﻿using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Sync;
using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.EntityFrameworkCore;

[ConnectionStringName(AttendanceDbProperties.ConnectionStringName)]
public interface IAttendanceDbContext : IEfCoreDbContext
{
    DbSet<Department> Departments { get; }
    DbSet<Employee> Employees { get; }
    DbSet<EmployeeRuleSpan> EmployeeRuleSpans { get; }
    DbSet<EmployeeRuleObservation> EmployeeRuleObservations { get; }
    DbSet<WeComRawPunchRow> WeComRawPunchRows { get; }
    DbSet<UnboundAccount> UnboundAccounts { get; }
    DbSet<EmployeeTag> EmployeeTags { get; }
    DbSet<EmployeeTagMember> EmployeeTagMembers { get; }
    DbSet<Shift> Shifts { get; }
    DbSet<HolidayCalendar> HolidayCalendars { get; }
    DbSet<StatutoryHolidayYear> StatutoryHolidayYears { get; }
    DbSet<AttendanceGroup> AttendanceGroups { get; }
    DbSet<RuleGroupMapping> RuleGroupMappings { get; }
    DbSet<EmployeeAssignment> EmployeeAssignments { get; }
    DbSet<AssignmentRule> AssignmentRules { get; }
    DbSet<ScheduleOverride> ScheduleOverrides { get; }
    DbSet<EmployeeDaySchedule> EmployeeDaySchedules { get; }
    DbSet<OffScheduleReview> OffScheduleReviews { get; }
    DbSet<PunchRecord> PunchRecords { get; }
    DbSet<LeaveRequest> LeaveRequests { get; }
    DbSet<OutingRequest> OutingRequests { get; }
    DbSet<BusinessTripRequest> BusinessTripRequests { get; }
    DbSet<MakeupRequest> MakeupRequests { get; }
    DbSet<ImportBatch> ImportBatches { get; }
    DbSet<BulkImportTask> BulkImportTasks { get; }
    DbSet<RequestPolicy> RequestPolicies { get; }
    DbSet<AttendanceDay> AttendanceDays { get; }
    DbSet<RecalculationRun> RecalculationRuns { get; }
    DbSet<RecalculationFailedItem> RecalculationFailedItems { get; }
    DbSet<RecalculationRunEmployee> RecalculationRunEmployees { get; }
    DbSet<SyncRun> SyncRuns { get; }
    DbSet<SyncRunItem> SyncRunItems { get; }
    DbSet<WeComMemberPresence> WeComMemberPresences { get; }
    DbSet<WeComUnwrittenPunch> WeComUnwrittenPunches { get; }
    DbSet<AttendancePeriod> AttendancePeriods { get; }
    DbSet<EmployeePeriodSummary> EmployeePeriodSummaries { get; }
    DbSet<PeriodInspection> PeriodInspections { get; }
    DbSet<ReconcileSnapshot> ReconcileSnapshots { get; }
    DbSet<DepartmentSheet> DepartmentSheets { get; }
    DbSet<DepartmentSheetSource> DepartmentSheetSources { get; }
    DbSet<OvertimeRequest> OvertimeRequests { get; }
    DbSet<OvertimeMachinePerson> OvertimeMachinePeople { get; }
    DbSet<OvertimeMachinePunch> OvertimeMachinePunches { get; }
    DbSet<OvertimeMachineRule> OvertimeMachineRules { get; }
    DbSet<OvertimeDecision> OvertimeDecisions { get; }
    DbSet<AttendanceCorrection> Corrections { get; }
    DbSet<PendingAccountRow> PendingAccountRows { get; }
    DbSet<McpKey> McpKeys { get; }
}
