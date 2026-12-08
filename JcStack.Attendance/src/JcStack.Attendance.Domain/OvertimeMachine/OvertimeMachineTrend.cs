using System;
using System.Collections.Generic;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>本人在职期间当月已过的工作日数与全部工作日数。</summary>
public sealed record OvertimeMachineProgress(int ElapsedWorkdays, int Workdays);

/// <summary>月中推测月底的有效时长：按已过工作日的平均值摊到本人当月全部工作日。是推测，不改「是否达标」。</summary>
public static class OvertimeMachineTrend
{
    /// <summary>只数在职的工作日；在职日不知道是不是工作日，或在职期间没有工作日，都无从推算，返回空。</summary>
    public static OvertimeMachineProgress? CountProgress(IEnumerable<(DateOnly Date, bool Employed, DayKind? Kind)> daysOfMonth, DateOnly lastElapsed)
    {
        var (elapsed, all) = (0, 0);
        foreach (var (date, employed, kind) in daysOfMonth)
        {
            if (!employed) continue;
            if (kind == null) return null;
            if (kind != DayKind.ScheduledWorkday) continue;
            all++;
            if (date <= lastElapsed) elapsed++;
        }
        return all == 0 ? null : new OvertimeMachineProgress(elapsed, all);
    }

    /// <summary>还没有已过的工作日就没有可摊的平均值，返回空。</summary>
    public static int? ProjectMinutes(int minutesSoFar, OvertimeMachineProgress progress)
        => progress.ElapsedWorkdays == 0 ? null
            : (int)Math.Round((decimal)minutesSoFar * progress.Workdays / progress.ElapsedWorkdays, MidpointRounding.AwayFromZero);
}
