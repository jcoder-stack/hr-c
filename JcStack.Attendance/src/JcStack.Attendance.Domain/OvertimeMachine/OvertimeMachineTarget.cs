using System;
using System.Collections.Generic;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>一个自然月里本人在职期间的工作日数与全部工作日数。</summary>
public sealed record MonthWorkdays(int Own, int All);

/// <summary>一个人当月的目标时长；整月在职的人 <paramref name="Workdays"/> 为空，不折算。</summary>
public sealed record OvertimeMachineTarget(decimal MonthlyHours, MonthWorkdays? Workdays)
{
    public decimal Hours => Workdays is { } w ? MonthlyHours * w.Own / w.All : MonthlyHours;

    /// <summary>按保留两位的小时比，与页面和导出写出来的数一致；正好等于算达到。</summary>
    public bool IsReached(int minutes) => Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero) >= Hours;

    /// <summary>当月任一天不知道是不是工作日，或全月没有工作日，都无从折算，返回空。</summary>
    public static MonthWorkdays? CountWorkdays(IEnumerable<(bool Employed, DayKind? Kind)> daysOfMonth)
    {
        var (own, all) = (0, 0);
        foreach (var (employed, kind) in daysOfMonth)
        {
            if (kind == null) return null;
            if (kind != DayKind.ScheduledWorkday) continue;
            all++;
            if (employed) own++;
        }
        return all == 0 ? null : new MonthWorkdays(own, all);
    }
}
