using System.Threading.Tasks;
using JcStack.Attendance.Timing;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Schedule;

/// <summary>目录同步后的对账作业：只对账这批员工命中的规则。对账幂等，重复入队只是多跑一遍。</summary>
public class ReconcileAssignmentRulesJob : AsyncBackgroundJob<ReconcileAssignmentRulesArgs>, ITransientDependency
{
    private readonly IUnitOfWorkManager _uow;
    private readonly ICurrentTenant _currentTenant;
    private readonly AssignmentRuleExpander _expander;
    private readonly ScheduleRegenerationRequester _regeneration;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClock _clock;

    public ReconcileAssignmentRulesJob(IUnitOfWorkManager uow, ICurrentTenant currentTenant, AssignmentRuleExpander expander,
        ScheduleRegenerationRequester regeneration, ITenantTimeZoneProvider tenantTimeZone, IClock clock)
    {
        _uow = uow; _currentTenant = currentTenant; _expander = expander;
        _regeneration = regeneration; _tenantTimeZone = tenantTimeZone; _clock = clock;
    }

    public override async Task ExecuteAsync(ReconcileAssignmentRulesArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        using (var uow = _uow.Begin(requiresNew: true, isTransactional: true))
        {
            var outcome = await _expander.ExpandForEmployeesAsync(args.EmployeeIds);
            if (outcome.AffectedEmployeeIds.Count > 0)
            {
                // 新人回填会把分配建到入职日，只从今天起重排会漏掉回填的那几天；上界由 requester 按地平线夹紧
                var today = LocalTime.ToLocalDate(_clock.Now, await _tenantTimeZone.GetAsync());
                var from = outcome.EarliestEffectiveDate is { } earliest && earliest < today ? earliest : today;
                await _regeneration.RequestAsync(outcome.AffectedEmployeeIds, from, null);
            }
            await uow.CompleteAsync();
        }
    }
}
