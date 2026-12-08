using System;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

public enum ScheduleSwapProblem
{
    None,
    SameDay,
    NotEmployed,
    NotOpposite
}

/// <summary>调班查验的结论；<see cref="Date"/> 是出问题的那一天。</summary>
public sealed record ScheduleSwapCheck(ScheduleSwapProblem Problem, DateOnly? Date = null)
{
    public bool Ok => Problem == ScheduleSwapProblem.None;
}

/// <summary>
/// 调班是拿一个原本不上班的日子换一个原本上班的日子，同一个人、两天都在职。
/// 两天原本同为上班（或同为不上班）时写进去只是单改了一天、出勤天数跟着变，不是调班。
/// 「原本」按当前配置现算（含已有的例外排班），不依赖排班行是否已生成，所以地平线以外的日子也判得准。
/// 接口与导入共用这一份口径。
/// </summary>
public class ScheduleSwapChecker : DomainService
{
    private readonly ScheduleManager _scheduleManager;

    public ScheduleSwapChecker(ScheduleManager scheduleManager) => _scheduleManager = scheduleManager;

    public virtual async Task<ScheduleSwapCheck> CheckAsync(Employee employee, DateOnly workDate, DateOnly restDate)
    {
        if (workDate == restDate) return new(ScheduleSwapProblem.SameDay, workDate);
        foreach (var date in new[] { workDate, restDate })
            if (!employee.IsActiveOn(date)) return new(ScheduleSwapProblem.NotEmployed, date);

        if ((await _scheduleManager.ResolveAsync(employee.Id, workDate))?.Kind == DayKind.ScheduledWorkday)
            return new(ScheduleSwapProblem.NotOpposite, workDate);
        if ((await _scheduleManager.ResolveAsync(employee.Id, restDate)) is { } rest && rest.Kind != DayKind.ScheduledWorkday)
            return new(ScheduleSwapProblem.NotOpposite, restDate);
        return new(ScheduleSwapProblem.None);
    }
}
