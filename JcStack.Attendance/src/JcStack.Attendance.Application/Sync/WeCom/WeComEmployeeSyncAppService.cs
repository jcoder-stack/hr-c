using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Sync;

/// <summary>个人日历上「同步企微」按钮的后端：只同步一个人、一个周期，在请求内完成。</summary>
[Authorize(AttendancePermissions.Sync.Run)]
public class WeComEmployeeSyncAppService : AttendanceAppService, IWeComEmployeeSyncAppService
{
    private readonly PeriodManager _periods;
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IImportBatchRepository _batches;
    private readonly WeComConnectionReader _connections;
    private readonly WeComAttendanceSyncRunner _runner;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IAttendanceDayRepository _days;
    private readonly IUnitOfWorkManager _unitOfWorkManager;

    public WeComEmployeeSyncAppService(PeriodManager periods, IEmployeeRepository employees, IEmployeeDayScheduleRepository schedules,
        IImportBatchRepository batches, WeComConnectionReader connections, WeComAttendanceSyncRunner runner,
        ITenantTimeZoneProvider tenantTimeZone, IAttendanceDayRepository days, IUnitOfWorkManager unitOfWorkManager)
    {
        _periods = periods; _employees = employees; _schedules = schedules; _batches = batches; _connections = connections;
        _runner = runner; _tenantTimeZone = tenantTimeZone; _days = days; _unitOfWorkManager = unitOfWorkManager;
    }

    public virtual async Task<WeComEmployeeSyncStateDto> GetStateAsync(Guid employeeId, string code)
    {
        var plan = await PlanAsync(employeeId, code);
        return new WeComEmployeeSyncStateDto
        {
            Block = plan.Block, From = plan.From, To = plan.To, LastFileImportAtUtc = plan.LastFileImportAtUtc,
            RecalculationPending = plan.Block == EmployeeSyncBlock.None && await IsRecalculationPendingAsync(employeeId, code)
        };
    }

    private async Task<bool> IsRecalculationPendingAsync(Guid employeeId, string code)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var period = await _periods.GetRequiredAsync(code);
        var syncedAt = await _batches.GetEmployeeLastSyncedAtAsync(employeeId, period.DateFrom, period.DateTo);
        var days = await _days.GetListAsync(employeeId, period.DateFrom, period.DateTo);
        await uow.CompleteAsync();
        return EmployeeSyncRecalculation.IsPending(syncedAt, days.Count == 0 ? null : days.Max(d => d.CalculatedAtUtc));
    }

    // 同步器自己开 requiresNew 事务；外层工作单元占着连接或事务会让它读不到刚提交的数据
    [UnitOfWork(IsDisabled = true)]
    public virtual async Task<WeComEmployeeSyncResultDto> SyncAsync(Guid employeeId, string code, DateOnly? from = null, DateOnly? to = null)
    {
        var plan = await PlanAsync(employeeId, code, from, to);
        if (plan.Block != EmployeeSyncBlock.None)
            throw new UserFriendlyException(L[$"Sync:EmployeeBlocked:{plan.Block}"]);

        var run = await _runner.RunForEmployeeAsync(employeeId, plan.From!.Value, plan.To!.Value, plan.PunchToUtc, CurrentUser.Id);
        var notices = run.Items.Where(i => i.Type is SyncRunItemType.RecalculationSkipped or SyncRunItemType.PunchDayNotInReport or SyncRunItemType.ApiPunchRemoved).Select(i => i.Message).ToList();
        return new WeComEmployeeSyncResultDto
        {
            RunId = run.Id,
            PunchesCreated = run.PunchesCreated,
            ApprovalsCreated = run.ApprovalsCreated,
            ApprovalsUpdated = run.ApprovalsUpdated,
            ApprovalsRevoked = run.ApprovalsRevoked,
            RecalculationStarted = notices.Count == 0,
            Notices = notices
        };
    }

    private sealed record SyncPlan(EmployeeSyncBlock Block, DateOnly? From, DateOnly? To, DateTime PunchToUtc, DateTime? LastFileImportAtUtc);

    private async Task<SyncPlan> PlanAsync(Guid employeeId, string code, DateOnly? requestedFrom = null, DateOnly? requestedTo = null)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var period = await _periods.GetRequiredAsync(code);
        var employee = await _employees.GetAsync(employeeId, includeDetails: true);
        var connection = await _connections.ReadAsync();
        var tz = await _tenantTimeZone.GetAsync();
        var now = Clock.Now;

        var (block, from, to) = EmployeeSyncEligibility.Evaluate(connection != null, connection?.SyncFrom, employee.FindExternalId(ExternalIdProvider.WeCom),
            employee.LeaveDate, period.DateFrom, period.DateTo, period.IsClosed, LocalTime.ToLocalDate(now, tz));
        if (block == EmployeeSyncBlock.None)
            (from, to) = EmployeeSyncEligibility.Narrow((from!.Value, to!.Value), requestedFrom, requestedTo);
        var lastFileImport = (await _batches.FindLatestAsync(ImportKind.Punch, ImportBatchOrigin.Upload))?.CreationTime;
        var punchTo = block == EmployeeSyncBlock.None ? await PunchToAsync(employeeId, to!.Value, tz, now) : now;
        await uow.CompleteAsync();
        return new SyncPlan(block, from, to, punchTo, lastFileImport);
    }

    /// <summary>同步范围最后一天的夜班在次日凌晨才下班，那张下班卡也算这一天，所以终点取最后一天排班的窗口结束；
    /// 但不早于次日零点：后面的日子从零点拉起，窗口之后、零点之前的卡不在这里拉就再也拉不到。
    /// 最后一天是今天时后面的时刻还没发生，取当前时刻。</summary>
    private async Task<DateTime> PunchToAsync(Guid employeeId, DateOnly syncTo, TimeZoneInfo tz, DateTime now)
    {
        var last = (await _schedules.GetListAsync(employeeId, syncTo, syncTo)).FirstOrDefault();
        var end = LocalTime.ToUtc(syncTo.AddDays(1), TimeSpan.Zero, tz);
        if (last?.WindowEndUtc is { } window && window > end) end = window;
        return end < now ? end : now;
    }
}
