using System.Threading.Tasks;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Settlement;

/// <summary>重算收尾后的周期汇总：HR 点一次重算就该看到新的汇总数，「汇总」按钮只留给改了口径、不必重算的场景。
/// 单独一个作业而不是跟在重算事务里：汇总失败由作业框架记录并重试，不会回滚已经完成的 Run。</summary>
public class SummarizePeriodJob : AsyncBackgroundJob<SummarizePeriodArgs>, ITransientDependency
{
    private readonly IUnitOfWorkManager _uow;
    private readonly ICurrentTenant _currentTenant;
    private readonly IAttendancePeriodRepository _periods;
    private readonly PeriodManager _manager;

    public SummarizePeriodJob(IUnitOfWorkManager uow, ICurrentTenant currentTenant, IAttendancePeriodRepository periods, PeriodManager manager)
    {
        _uow = uow; _currentTenant = currentTenant; _periods = periods; _manager = manager;
    }

    public override async Task ExecuteAsync(SummarizePeriodArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        using (var uow = _uow.Begin(requiresNew: true, isTransactional: true))
        {
            var period = await _periods.FindByCodeAsync(args.PeriodCode);
            // 周期由派生逻辑按排班范围重建，入队时存在、执行时消失是正常的
            if (period == null) return;
            // 封账周期已定格；重算发起时有守卫，但入队到执行之间仍可能被封
            if (period.IsClosed) return;
            await _manager.SummarizeAsync(period);
            await uow.CompleteAsync();
        }
    }
}
