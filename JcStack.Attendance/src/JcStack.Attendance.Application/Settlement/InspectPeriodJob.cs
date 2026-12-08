using System.Threading.Tasks;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Settlement;

/// <summary>后台巡检作业：整次巡检是全量重算，重复入队只是多跑一遍，结果相同。</summary>
public class InspectPeriodJob : AsyncBackgroundJob<InspectPeriodArgs>, ITransientDependency
{
    private readonly IUnitOfWorkManager _uow;
    private readonly ICurrentTenant _currentTenant;
    private readonly IAttendancePeriodRepository _periods;
    private readonly PeriodInspector _inspector;

    public InspectPeriodJob(IUnitOfWorkManager uow, ICurrentTenant currentTenant, IAttendancePeriodRepository periods, PeriodInspector inspector)
    {
        _uow = uow; _currentTenant = currentTenant; _periods = periods; _inspector = inspector;
    }

    public override async Task ExecuteAsync(InspectPeriodArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        using (var uow = _uow.Begin(requiresNew: true, isTransactional: true))
        {
            var period = await _periods.FindByCodeAsync(args.PeriodCode);
            // 周期由派生逻辑按排班范围重建，入队时存在、执行时消失是正常的，下一次触发会再巡检
            if (period == null) return;
            await _inspector.InspectAsync(period);
            await uow.CompleteAsync();
        }
    }
}
