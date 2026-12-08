using System;
using System.Threading.Tasks;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Sync;

/// <summary>整期同步的前置条件评估：点击入队时和后台作业开跑时用同一份判断，两处不会各算各的。</summary>
public class WeComPeriodSyncGate : ITransientDependency
{
    private readonly WeComConnectionReader _connections;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClock _clock;

    public WeComPeriodSyncGate(WeComConnectionReader connections, ITenantTimeZoneProvider tenantTimeZone, IClock clock)
    {
        _connections = connections; _tenantTimeZone = tenantTimeZone; _clock = clock;
    }

    public virtual async Task<(PeriodSyncBlock Block, DateOnly? From, DateOnly? To)> EvaluateAsync(AttendancePeriod period)
    {
        var connection = await _connections.ReadAsync();
        var today = LocalTime.ToLocalDate(_clock.Now, await _tenantTimeZone.GetAsync());
        return WeComPeriodSyncPlanner.Evaluate(connection != null, connection?.SyncFrom, period.DateFrom, period.DateTo, period.IsClosed, today);
    }

    /// <summary>这个周期同步时的假勤范围，确认框据它告诉 HR 会碰到哪些日子。</summary>
    public virtual async Task<PeriodApprovalWindow> GetApprovalWindowAsync(AttendancePeriod period)
        => WeComSyncWindow.ForPeriodApprovals(period.DateFrom, period.DateTo, await _connections.ReadApprovalMonthsAroundAsync(), (await _connections.ReadAsync())?.SyncFrom, _clock.Now, await _tenantTimeZone.GetAsync());
}
