using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Settlement;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Sync;

/// <summary>周期工作台上「同步企微」按钮的后端：只排队，同步本身在后台作业里跑。</summary>
[Authorize(AttendancePermissions.Sync.Run)]
public class WeComPeriodSyncAppService : AttendanceAppService, IWeComPeriodSyncAppService
{
    /// <summary>排队这么久还没开跑，多半是作业丢了或进程重启；不标失败就会一直挡住新的同步。</summary>
    private static readonly TimeSpan QueueTimeout = TimeSpan.FromMinutes(30);

    private readonly PeriodManager _periods;
    private readonly WeComPeriodSyncGate _gate;
    private readonly ISyncRunRepository _runs;
    private readonly IBackgroundJobManager _jobs;
    private readonly IAbpDistributedLock _lock;
    private readonly IUnitOfWorkManager _unitOfWorkManager;

    public WeComPeriodSyncAppService(PeriodManager periods, WeComPeriodSyncGate gate, ISyncRunRepository runs, IBackgroundJobManager jobs,
        IAbpDistributedLock distributedLock, IUnitOfWorkManager unitOfWorkManager)
    {
        _periods = periods; _gate = gate; _runs = runs; _jobs = jobs; _lock = distributedLock; _unitOfWorkManager = unitOfWorkManager;
    }

    public virtual async Task<WeComPeriodSyncStateDto> GetStateAsync(string code)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var period = await _periods.GetRequiredAsync(code);
        var (block, from, to) = await _gate.EvaluateAsync(period);
        var (stale, live) = await PartitionAsync(await _runs.GetActiveListAsync(SyncSource.WeComAttendance));
        var state = await BuildStateAsync(code, block, from, to, live.Count > 0, stale);
        await FillApprovalRangeAsync(state, period);
        await uow.CompleteAsync();
        return state;
    }

    // 排队后的作业要读到这里提交的记录，所以不能被外层事务包住
    [UnitOfWork(IsDisabled = true)]
    public virtual async Task<WeComPeriodSyncStateDto> StartAsync(string code)
    {
        await using var handle = await _lock.TryAcquireAsync($"wecom-period-sync-start:{CurrentTenant.Id?.ToString() ?? "host"}", TimeSpan.FromSeconds(5));
        if (handle is null) throw new BusinessException(AttendanceErrorCodes.SyncAlreadyRunning);

        Guid runId;
        WeComPeriodSyncStateDto state;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            var period = await _periods.GetRequiredAsync(code);
            var (block, from, to) = await _gate.EvaluateAsync(period);
            if (block != PeriodSyncBlock.None)
                throw new BusinessException(AttendanceErrorCodes.PeriodSyncBlocked).WithData("Reason", L[$"Sync:PeriodBlocked:{block}"].Value);

            var (stale, live) = await PartitionAsync(await _runs.GetActiveListAsync(SyncSource.WeComAttendance));
            foreach (var (run, reason) in stale)
            {
                run.Fail(Clock.Now, reason);
                await _runs.UpdateAsync(run);
            }
            if (live.Count > 0) throw new BusinessException(AttendanceErrorCodes.SyncAlreadyRunning);

            runId = GuidGenerator.Create();
            await _runs.InsertAsync(SyncRun.CreateQueued(runId, CurrentTenant.Id, code, CurrentUser.Id, Clock.Now));
            await uow.CompleteAsync();
            state = new WeComPeriodSyncStateDto { Block = block, From = from, To = to, Active = true };
            await FillApprovalRangeAsync(state, period);
        }

        // 记录提交之后再入队，作业不会先于记录开跑；入队失败留下的排队记录由超时清理
        try
        {
            await _jobs.EnqueueAsync(new WeComPeriodSyncArgs(CurrentTenant.Id, runId, code));
        }
        catch
        {
            // 没有作业会来接这条记录，留着排队会让之后的同步白白被挡半小时
            await FailQueuedAsync(runId, L["Sync:EnqueueFailed"].Value);
            throw;
        }
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            state.LastRun = ToDto(await _runs.FindLatestForPeriodAsync(code));
            await uow.CompleteAsync();
        }
        return state;
    }

    private async Task FillApprovalRangeAsync(WeComPeriodSyncStateDto state, AttendancePeriod period)
    {
        if (state.Block != PeriodSyncBlock.None) return;
        var window = await _gate.GetApprovalWindowAsync(period);
        state.ApprovalFrom = window.From;
        state.ApprovalTo = window.To;
    }

    private async Task FailQueuedAsync(Guid runId, string reason)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var run = await _runs.FindAsync(runId);
        if (run is { Status: SyncRunStatus.Queued })
        {
            run.Fail(Clock.Now, reason);
            await _runs.UpdateAsync(run);
        }
        await uow.CompleteAsync();
    }

    /// <summary>
    /// 把进行中的记录分成仍有效的和已作废的：排队超时的、以及标着运行中却没人持有同步锁的（收尾写入失败或进程中断留下的）。
    /// 持有锁就说明同步确实在跑，哪怕是按人同步占着也不去动它。
    /// </summary>
    private async Task<(List<(SyncRun Run, string Reason)> Stale, List<SyncRun> Live)> PartitionAsync(List<SyncRun> active)
    {
        var now = Clock.Now;
        var stale = active.Where(r => r.Status == SyncRunStatus.Queued && now - r.StartedAtUtc > QueueTimeout)
            .Select(r => (r, L["Sync:QueueTimedOut"].Value)).ToList();
        if (active.Any(r => r.Status == SyncRunStatus.Running) && !await IsRunnerBusyAsync())
            stale.AddRange(active.Where(r => r.Status == SyncRunStatus.Running).Select(r => (r, L["Sync:RunAbandoned"].Value)));
        var staleIds = stale.Select(s => s.r.Id).ToHashSet();
        return (stale, active.Where(r => !staleIds.Contains(r.Id)).ToList());
    }

    private async Task<bool> IsRunnerBusyAsync()
    {
        await using var handle = await _lock.TryAcquireAsync(WeComAttendanceSyncRunner.LockName(CurrentTenant.Id), TimeSpan.Zero);
        return handle == null;
    }

    private async Task<WeComPeriodSyncStateDto> BuildStateAsync(string code, PeriodSyncBlock block, DateOnly? from, DateOnly? to, bool active,
        IReadOnlyList<(SyncRun Run, string Reason)> stale)
    {
        var last = await _runs.FindLatestForPeriodAsync(code);
        var dto = ToDto(last);
        // 作废的记录在下次开始同步时才会真正标失败；这之前也不能让它显示成进行中，否则按钮可点、摘要却说还在跑
        if (dto != null && stale.FirstOrDefault(s => s.Run.Id == last!.Id) is { Run: not null } found)
        {
            dto.Status = SyncRunStatus.Failed;
            dto.FailureReason = found.Reason;
        }
        return new() { Block = block, From = from, To = to, Active = active, LastRun = dto };
    }

    private static WeComPeriodSyncRunDto? ToDto(SyncRun? run)
    {
        if (run == null) return null;
        var (toHandle, informational) = WeComSyncResultGroups.Of(run.Items.ToList());
        return new WeComPeriodSyncRunDto
        {
            RunId = run.Id,
            Status = run.Status,
            Trigger = run.Trigger,
            StartedAtUtc = run.StartedAtUtc,
            FinishedAtUtc = run.FinishedAtUtc,
            FailureReason = run.FailureReason,
            Members = run.Members,
            RosterActiveEmployees = run.RosterActiveEmployees,
            CoveredEmployees = run.CoveredEmployees,
            PunchesCreated = run.PunchesCreated,
            ApprovalsCreated = run.ApprovalsCreated,
            ApprovalsUpdated = run.ApprovalsUpdated,
            ApprovalsRevoked = run.ApprovalsRevoked,
            ToHandle = toHandle,
            Informational = informational
        };
    }
}
