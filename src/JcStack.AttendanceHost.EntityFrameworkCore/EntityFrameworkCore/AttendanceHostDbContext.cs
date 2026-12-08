using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.McpKeys;
using Microsoft.EntityFrameworkCore;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Sync;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.BackgroundJobs.EntityFrameworkCore;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.Modeling;
using Volo.Abp.FeatureManagement.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.PermissionManagement.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.TenantManagement;
using Volo.Abp.TenantManagement.EntityFrameworkCore;

namespace JcStack.AttendanceHost.EntityFrameworkCore;

[ReplaceDbContext(typeof(IIdentityDbContext))]
[ReplaceDbContext(typeof(ITenantManagementDbContext))]
[ReplaceDbContext(typeof(IAttendanceDbContext))]
[ConnectionStringName("Default")]
public class AttendanceHostDbContext :
    AbpDbContext<AttendanceHostDbContext>,
    ITenantManagementDbContext,
    IIdentityDbContext,
    IAttendanceDbContext
{
    public DbSet<Department> Departments { get; set; }
    public DbSet<Employee> Employees { get; set; }
    public DbSet<EmployeeRuleSpan> EmployeeRuleSpans { get; set; }
    public DbSet<EmployeeRuleObservation> EmployeeRuleObservations { get; set; }
    public DbSet<WeComRawPunchRow> WeComRawPunchRows { get; set; } = null!;
    public DbSet<UnboundAccount> UnboundAccounts { get; set; }
    public DbSet<EmployeeTag> EmployeeTags { get; set; }
    public DbSet<EmployeeTagMember> EmployeeTagMembers { get; set; }
    public DbSet<Shift> Shifts { get; set; }
    public DbSet<HolidayCalendar> HolidayCalendars { get; set; }
    public DbSet<StatutoryHolidayYear> StatutoryHolidayYears { get; set; }
    public DbSet<AttendanceGroup> AttendanceGroups { get; set; }
    public DbSet<RuleGroupMapping> RuleGroupMappings { get; set; }
    public DbSet<EmployeeAssignment> EmployeeAssignments { get; set; }
    public DbSet<AssignmentRule> AssignmentRules { get; set; }
    public DbSet<ScheduleOverride> ScheduleOverrides { get; set; }
    public DbSet<EmployeeDaySchedule> EmployeeDaySchedules { get; set; }
    public DbSet<OffScheduleReview> OffScheduleReviews { get; set; }
    public DbSet<PunchRecord> PunchRecords { get; set; }
    public DbSet<LeaveRequest> LeaveRequests { get; set; }
    public DbSet<OutingRequest> OutingRequests { get; set; }
    public DbSet<BusinessTripRequest> BusinessTripRequests { get; set; }
    public DbSet<MakeupRequest> MakeupRequests { get; set; }
    public DbSet<ImportBatch> ImportBatches { get; set; }
    public DbSet<BulkImportTask> BulkImportTasks { get; set; }
    public DbSet<RequestPolicy> RequestPolicies { get; set; }
    public DbSet<AttendanceDay> AttendanceDays { get; set; }
    public DbSet<RecalculationRun> RecalculationRuns { get; set; }
    public DbSet<RecalculationFailedItem> RecalculationFailedItems { get; set; }
    public DbSet<RecalculationRunEmployee> RecalculationRunEmployees { get; set; }
    public DbSet<SyncRun> SyncRuns { get; set; }
    public DbSet<SyncRunItem> SyncRunItems { get; set; }
    public DbSet<WeComMemberPresence> WeComMemberPresences { get; set; }
    public DbSet<WeComUnwrittenPunch> WeComUnwrittenPunches { get; set; }
    public DbSet<AttendancePeriod> AttendancePeriods { get; set; }
    public DbSet<EmployeePeriodSummary> EmployeePeriodSummaries { get; set; }
    public DbSet<PeriodInspection> PeriodInspections { get; set; }
    public DbSet<ReconcileSnapshot> ReconcileSnapshots { get; set; }
    public DbSet<DepartmentSheet> DepartmentSheets { get; set; } = null!;
    public DbSet<DepartmentSheetSource> DepartmentSheetSources { get; set; } = null!;
    public DbSet<OvertimeRequest> OvertimeRequests { get; set; }
    public DbSet<OvertimeMachinePerson> OvertimeMachinePeople { get; set; } = null!;
    public DbSet<OvertimeMachinePunch> OvertimeMachinePunches { get; set; } = null!;
    public DbSet<OvertimeMachineRule> OvertimeMachineRules { get; set; } = null!;
    public DbSet<OvertimeDecision> OvertimeDecisions { get; set; }
    public DbSet<AttendanceCorrection> Corrections { get; set; }
    public DbSet<PendingAccountRow> PendingAccountRows { get; set; }
    public DbSet<McpKey> McpKeys { get; set; }

    #region Entities from the modules

    /* Notice: We only implemented IIdentityProDbContext and ISaasDbContext
     * and replaced them for this DbContext. This allows you to perform JOIN
     * queries for the entities of these modules over the repositories easily. You
     * typically don't need that for other modules. But, if you need, you can
     * implement the DbContext interface of the needed module and use ReplaceDbContext
     * attribute just like IIdentityProDbContext and ISaasDbContext.
     *
     * More info: Replacing a DbContext of a module ensures that the related module
     * uses this DbContext on runtime. Otherwise, it will use its own DbContext class.
     */

    // Identity
    public DbSet<IdentityUser> Users { get; set; }
    public DbSet<IdentityRole> Roles { get; set; }
    public DbSet<IdentityClaimType> ClaimTypes { get; set; }
    public DbSet<OrganizationUnit> OrganizationUnits { get; set; }
    public DbSet<IdentitySecurityLog> SecurityLogs { get; set; }
    public DbSet<IdentityLinkUser> LinkUsers { get; set; }
    public DbSet<IdentityUserDelegation> UserDelegations { get; set; }
    public DbSet<IdentitySession> Sessions { get; set; }

    // Tenant Management
    public DbSet<Tenant> Tenants { get; set; }
    public DbSet<TenantConnectionString> TenantConnectionStrings { get; set; }

    #endregion

    public AttendanceHostDbContext(DbContextOptions<AttendanceHostDbContext> options)
        : base(options)
    {

    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        /* Include modules to your migration db context */

        builder.ConfigurePermissionManagement();
        builder.ConfigureSettingManagement();
        builder.ConfigureBackgroundJobs();
        builder.ConfigureAuditLogging();
        builder.ConfigureFeatureManagement();
        builder.ConfigureIdentity();
        builder.ConfigureOpenIddict();
        builder.ConfigureTenantManagement();
        builder.ConfigureBlobStoring();
        builder.ConfigureAttendance();

        /* Configure your own tables/entities inside here */

        //builder.Entity<YourEntity>(b =>
        //{
        //    b.ToTable(AttendanceHostConsts.DbTablePrefix + "YourEntities", AttendanceHostConsts.DbSchema);
        //    b.ConfigureByConvention(); //auto configure for the base class props
        //    //...
        //});
    }
}
