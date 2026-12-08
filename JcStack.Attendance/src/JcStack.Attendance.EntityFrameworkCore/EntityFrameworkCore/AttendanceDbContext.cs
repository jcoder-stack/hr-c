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
public class AttendanceDbContext : AbpDbContext<AttendanceDbContext>, IAttendanceDbContext
{
    public DbSet<Department> Departments { get; set; } = null!;
    public DbSet<Employee> Employees { get; set; } = null!;
    public DbSet<EmployeeRuleSpan> EmployeeRuleSpans { get; set; } = null!;
    public DbSet<EmployeeRuleObservation> EmployeeRuleObservations { get; set; } = null!;
    public DbSet<WeComRawPunchRow> WeComRawPunchRows { get; set; } = null!;
    public DbSet<UnboundAccount> UnboundAccounts { get; set; } = null!;
    public DbSet<EmployeeTag> EmployeeTags { get; set; } = null!;
    public DbSet<EmployeeTagMember> EmployeeTagMembers { get; set; } = null!;
    public DbSet<Shift> Shifts { get; set; } = null!;
    public DbSet<HolidayCalendar> HolidayCalendars { get; set; } = null!;
    public DbSet<StatutoryHolidayYear> StatutoryHolidayYears { get; set; } = null!;
    public DbSet<AttendanceGroup> AttendanceGroups { get; set; } = null!;
    public DbSet<RuleGroupMapping> RuleGroupMappings { get; set; } = null!;
    public DbSet<EmployeeAssignment> EmployeeAssignments { get; set; } = null!;
    public DbSet<AssignmentRule> AssignmentRules { get; set; } = null!;
    public DbSet<ScheduleOverride> ScheduleOverrides { get; set; } = null!;
    public DbSet<EmployeeDaySchedule> EmployeeDaySchedules { get; set; } = null!;
    public DbSet<OffScheduleReview> OffScheduleReviews { get; set; } = null!;
    public DbSet<PunchRecord> PunchRecords { get; set; } = null!;
    public DbSet<LeaveRequest> LeaveRequests { get; set; } = null!;
    public DbSet<OutingRequest> OutingRequests { get; set; } = null!;
    public DbSet<BusinessTripRequest> BusinessTripRequests { get; set; } = null!;
    public DbSet<MakeupRequest> MakeupRequests { get; set; } = null!;
    public DbSet<ImportBatch> ImportBatches { get; set; } = null!;
    public DbSet<BulkImportTask> BulkImportTasks { get; set; } = null!;
    public DbSet<RequestPolicy> RequestPolicies { get; set; } = null!;
    public DbSet<AttendanceDay> AttendanceDays { get; set; } = null!;
    public DbSet<RecalculationRun> RecalculationRuns { get; set; } = null!;
    public DbSet<RecalculationFailedItem> RecalculationFailedItems { get; set; } = null!;
    public DbSet<RecalculationRunEmployee> RecalculationRunEmployees { get; set; } = null!;
    public DbSet<SyncRun> SyncRuns { get; set; } = null!;
    public DbSet<SyncRunItem> SyncRunItems { get; set; } = null!;
    public DbSet<WeComMemberPresence> WeComMemberPresences { get; set; } = null!;
    public DbSet<WeComUnwrittenPunch> WeComUnwrittenPunches { get; set; } = null!;
    public DbSet<AttendancePeriod> AttendancePeriods { get; set; } = null!;
    public DbSet<EmployeePeriodSummary> EmployeePeriodSummaries { get; set; } = null!;
    public DbSet<PeriodInspection> PeriodInspections { get; set; } = null!;
    public DbSet<ReconcileSnapshot> ReconcileSnapshots { get; set; } = null!;
    public DbSet<DepartmentSheet> DepartmentSheets { get; set; } = null!;
    public DbSet<DepartmentSheetSource> DepartmentSheetSources { get; set; } = null!;
    public DbSet<OvertimeRequest> OvertimeRequests { get; set; } = null!;
    public DbSet<OvertimeMachinePerson> OvertimeMachinePeople { get; set; } = null!;
    public DbSet<OvertimeMachinePunch> OvertimeMachinePunches { get; set; } = null!;
    public DbSet<OvertimeMachineRule> OvertimeMachineRules { get; set; } = null!;
    public DbSet<OvertimeDecision> OvertimeDecisions { get; set; } = null!;
    public DbSet<AttendanceCorrection> Corrections { get; set; } = null!;
    public DbSet<PendingAccountRow> PendingAccountRows { get; set; } = null!;
    public DbSet<McpKey> McpKeys { get; set; } = null!;

    public AttendanceDbContext(DbContextOptions<AttendanceDbContext> options)
        : base(options)
    {

    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.ConfigureAttendance();
    }
}
