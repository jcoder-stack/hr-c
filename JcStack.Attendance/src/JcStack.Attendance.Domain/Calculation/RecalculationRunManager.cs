using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Services;
using Volo.Abp;

namespace JcStack.Attendance.Calculation;

public class RecalculationRunManager : DomainService
{
    private readonly IRecalculationRunRepository _runs;
    private readonly IEmployeeRepository _employees;
    private readonly ScheduleManager _scheduleManager;
    private readonly IBackgroundJobManager _jobs;
    private readonly IClosedPeriodGuard _closed;
    private readonly ISettlementLock _settlementLock;
    private readonly IAttendanceDayRepository _days;

    public RecalculationRunManager(IRecalculationRunRepository runs, IEmployeeRepository employees, ScheduleManager scheduleManager, IBackgroundJobManager jobs, IClosedPeriodGuard closed, ISettlementLock settlementLock, IAttendanceDayRepository days)
    {
        _runs = runs; _employees = employees; _scheduleManager = scheduleManager; _jobs = jobs; _closed = closed; _settlementLock = settlementLock; _days = days;
    }

    public virtual async Task<RecalculationRun> StartAsync(DateOnly from, DateOnly to, IReadOnlyList<Guid>? employeeIds, bool fromEmployeeSync = false)
    {
        // 与封账互斥：避免封账进行中时插入新 Run 并把作业排上队，作业跑起来会被封账逐日跳过
        if (!await _settlementLock.TryAcquireAsync())
            throw new BusinessException(AttendanceErrorCodes.SettlementBusy);
        var days = to.DayNumber - from.DayNumber + 1;
        if (days < 1 || days > AttendanceConsts.MaxRecalculationDays)
            throw new BusinessException(AttendanceErrorCodes.RecalculationRangeTooLarge).WithData("From", from).WithData("To", to);
        await _closed.ThrowIfIntersectsAsync(from, to);
        var active = await _runs.GetActiveOverlappingAsync(from, to);
        if (active.Count > 0)
            throw new BusinessException(AttendanceErrorCodes.RecalculationAlreadyRunning).WithData("RunId", active[0].Id);

        // 先把区间内的排班补齐，作业只读排班行
        await _scheduleManager.GenerateAsync(employeeIds, from, to);
        // 整期重算的对象是区间内任一天在职的人（按在职区间判，不看当前状态——区间之后才离职的人那段日子照样要算），
        // 再带上区间内留有日结果的人：离职日之后的旧结果只有被访问到才清得掉
        var targets = employeeIds?.Distinct().ToList()
            ?? (await _employees.GetListAsync()).Where(e => Enumerable.Range(0, days).Any(i => e.IsActiveOn(from.AddDays(i)))).Select(e => e.Id)
                .Union(await _days.GetEmployeeIdsWithDaysAsync(from, to)).ToList();

        var run = new RecalculationRun(GuidGenerator.Create(), CurrentTenant.Id, from, to, targets, targets.Count * days, fromEmployeeSync);
        if (targets.Count == 0) run.Complete(Clock.Now);
        // 作业可能在本 UoW 提交前被同步执行器拾取，先落库保证 Run 可见
        await _runs.InsertAsync(run, autoSave: true);
        foreach (var batch in targets.Chunk(AttendanceConsts.RecalculationBatchSize))
            await _jobs.EnqueueAsync(new RecalculateEmployeesArgs(CurrentTenant.Id, run.Id, batch, from, to));
        return run;
    }
}
