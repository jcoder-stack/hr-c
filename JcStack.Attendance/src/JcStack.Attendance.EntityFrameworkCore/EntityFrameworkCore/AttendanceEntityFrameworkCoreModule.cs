using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.McpKeys;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Modularity;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace JcStack.Attendance.EntityFrameworkCore;

[DependsOn(
    typeof(AttendanceDomainModule),
    typeof(AbpEntityFrameworkCoreModule)
)]
public class AttendanceEntityFrameworkCoreModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.AddAbpDbContext<AttendanceDbContext>(options =>
        {
            options.AddDefaultRepositories<IAttendanceDbContext>(includeAllEntities: true);

            options.AddRepository<Employee, EfCoreEmployeeRepository>();
            options.AddRepository<Department, EfCoreDepartmentRepository>();
            options.AddRepository<EmployeeRuleSpan, EfCoreEmployeeRuleSpanRepository>();
            options.AddRepository<EmployeeRuleObservation, EfCoreEmployeeRuleObservationRepository>();
            options.AddRepository<WeComRawPunchRow, EfCoreWeComRawPunchRowRepository>();
            options.AddRepository<UnboundAccount, EfCoreUnboundAccountRepository>();
            options.AddRepository<Shift, EfCoreShiftRepository>();
            options.AddRepository<HolidayCalendar, EfCoreHolidayCalendarRepository>();
            options.AddRepository<StatutoryHolidayYear, EfCoreStatutoryHolidayYearRepository>();
            options.AddRepository<AttendanceGroup, EfCoreAttendanceGroupRepository>();
            options.AddRepository<RuleGroupMapping, EfCoreRuleGroupMappingRepository>();
            options.AddRepository<EmployeeAssignment, EfCoreEmployeeAssignmentRepository>();
            options.AddRepository<AssignmentRule, EfCoreAssignmentRuleRepository>();
            options.AddRepository<ScheduleOverride, EfCoreScheduleOverrideRepository>();
            options.AddRepository<OffScheduleReview, EfCoreOffScheduleReviewRepository>();
            options.AddRepository<EmployeeDaySchedule, EfCoreEmployeeDayScheduleRepository>();
            options.AddRepository<PunchRecord, EfCorePunchRecordRepository>();
            options.AddRepository<LeaveRequest, EfCoreLeaveRequestRepository>();
            options.AddRepository<OutingRequest, EfCoreOutingRequestRepository>();
            options.AddRepository<BusinessTripRequest, EfCoreBusinessTripRequestRepository>();
            options.AddRepository<MakeupRequest, EfCoreMakeupRequestRepository>();
            options.AddRepository<ImportBatch, EfCoreImportBatchRepository>();
            options.AddRepository<BulkImportTask, EfCoreBulkImportTaskRepository>();
            options.AddRepository<RequestPolicy, EfCoreRequestPolicyRepository>();
            options.AddRepository<AttendanceDay, EfCoreAttendanceDayRepository>();
            options.AddRepository<RecalculationRun, EfCoreRecalculationRunRepository>();
            options.AddRepository<AttendancePeriod, EfCoreAttendancePeriodRepository>();
            options.AddRepository<EmployeePeriodSummary, EfCoreEmployeePeriodSummaryRepository>();
            options.AddRepository<PeriodInspection, EfCorePeriodInspectionRepository>();
            options.AddRepository<ReconcileSnapshot, EfCoreReconcileSnapshotRepository>();
            options.AddRepository<DepartmentSheet, EfCoreDepartmentSheetRepository>();
            options.AddRepository<DepartmentSheetSource, EfCoreDepartmentSheetSourceRepository>();
            options.AddRepository<OvertimeRequest, EfCoreOvertimeRequestRepository>();
            options.AddRepository<OvertimeMachinePerson, EfCoreOvertimeMachinePersonRepository>();
            options.AddRepository<OvertimeMachinePunch, EfCoreOvertimeMachinePunchRepository>();
            options.AddRepository<OvertimeMachineRule, EfCoreOvertimeMachineRuleRepository>();
            options.AddRepository<OvertimeDecision, EfCoreOvertimeDecisionRepository>();
            options.AddRepository<PendingAccountRow, EfCorePendingAccountRowRepository>();
            options.AddRepository<McpKey, EfCoreMcpKeyRepository>();
            options.AddRepository<SyncRun, EfCoreSyncRunRepository>();
            options.AddRepository<WeComMemberPresence, EfCoreWeComMemberPresenceRepository>();
            options.AddRepository<WeComUnwrittenPunch, EfCoreWeComUnwrittenPunchRepository>();
        });
    }

    public override Task OnApplicationInitializationAsync(ApplicationInitializationContext context) => EnsureAdvisoryLocksSupportedAsync(context);

    // 同步初始化（如 ABP 集成测试基类）只调这一个入口，不接上检查就会被跳过
    public override void OnApplicationInitialization(ApplicationInitializationContext context) => AsyncHelper.RunSync(() => EnsureAdvisoryLocksSupportedAsync(context));

    // 结算锁、批量导入创建锁、周期补建锁与排班生成锁只有 PostgreSQL 实现：换库后让宿主起不来，而不是等到封账、重复提交时互斥静默失效；替换了实现（含单测替身）就不查
    private static async Task EnsureAdvisoryLocksSupportedAsync(ApplicationInitializationContext context)
    {
        using var scope = context.ServiceProvider.CreateScope();
        var settlementLock = scope.ServiceProvider.GetRequiredService<ISettlementLock>() as EfCoreSettlementLock;
        var creationLock = scope.ServiceProvider.GetRequiredService<IBulkImportCreationLock>() as EfCoreBulkImportCreationLock;
        var periodLock = scope.ServiceProvider.GetRequiredService<IPeriodCreationLock>() as EfCorePeriodCreationLock;
        var scheduleLock = scope.ServiceProvider.GetRequiredService<IScheduleGenerationLock>() as EfCoreScheduleGenerationLock;
        if (settlementLock == null && creationLock == null && periodLock == null && scheduleLock == null) return;
        // 非事务工作单元只建 DbContext 不开连接，数据库暂时连不上也不影响启动
        using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
        if (settlementLock != null) await settlementLock.EnsureDatabaseSupportedAsync();
        if (creationLock != null) await creationLock.EnsureDatabaseSupportedAsync();
        if (periodLock != null) await periodLock.EnsureDatabaseSupportedAsync();
        if (scheduleLock != null) await scheduleLock.EnsureDatabaseSupportedAsync();
        await uow.CompleteAsync();
    }
}
