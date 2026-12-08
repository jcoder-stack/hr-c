using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

/// <summary>日报没有这一天、因而没写入的卡（当地时刻，不含「未打卡」占位行）。</summary>
public sealed record WeComUnreportedDay(string UserId, DateOnly Day, IReadOnlyList<DateTime> PunchesLocal);

public sealed record WeComPunchSelection(IReadOnlyList<WeComPunch> Kept, IReadOnlyList<WeComUnreportedDay> Unreported);

/// <summary>
/// 企微日报里有这一天，这天的卡才写入核算；日报只有次数和最早最晚，具体的卡仍取自打卡接口。
/// 日报次日早晨才生成，所以只有别的员工这一天已有日报行，才判这个人「日报没有这一天」；
/// 否则这一天不判，卡先写入。员工当天离职、被移出通讯录后日报再也查不到，核算靠这些卡兜底。
/// 日报确认没有这一天时，这些卡由接口卡对齐移除。
/// </summary>
public static class WeComPunchDayFilter
{
    private const string UnpunchedMark = "未打卡";

    /// <summary>应打卡时刻落在前一天跨零点班段的上班或下班点上，说明这是前一天夜班的卡，归属前一天。</summary>
    public static DateOnly AttributedDay(DateTime actualLocal, DateTime? scheduledLocal, Func<DateOnly, IEnumerable<WeComShiftSegment>> segmentsOn)
    {
        if (scheduledLocal is { } scheduled)
        {
            var previousDay = DateOnly.FromDateTime(scheduled).AddDays(-1);
            var previousMidnight = previousDay.ToDateTime(TimeOnly.MinValue);
            var isPreviousNight = segmentsOn(previousDay)
                .SelectMany(s => new[] { s.WorkSec, s.OffWorkSec })
                .Where(sec => sec >= SecondsPerDay)
                .Any(sec => previousMidnight.AddSeconds(sec) == scheduled);
            if (isPreviousNight) return previousDay;
        }
        return DateOnly.FromDateTime(actualLocal);
    }

    /// <param name="dayRules">日报行，要多查范围前一天，夜班的卡才判得出归属。</param>
    /// <param name="observedDays">日报已生成的日子；不在里面的日子不判，卡照常写入、不提示。</param>
    public static WeComPunchSelection Select(IReadOnlyList<WeComPunch> punches, IReadOnlyList<WeComDayRule> dayRules, IReadOnlySet<DateOnly> observedDays, TimeZoneInfo tz)
    {
        var reported = dayRules
            .GroupBy(r => (r.UserId, Day: LocalTime.ToLocalDate(r.DateUtc, tz)))
            .ToDictionary(g => g.Key, g => g.First().Segments);

        var kept = new List<WeComPunch>(punches.Count);
        var unreported = new Dictionary<(string UserId, DateOnly Day), List<DateTime>>();
        foreach (var punch in punches)
        {
            var actual = TimeZoneInfo.ConvertTimeFromUtc(punch.CheckinTimeUtc, tz);
            var scheduled = punch.SchCheckinTimeUtc is { } s ? TimeZoneInfo.ConvertTimeFromUtc(s, tz) : (DateTime?)null;
            var day = AttributedDay(actual, scheduled,
                d => reported.TryGetValue((punch.UserId, d), out var segments) ? segments : Array.Empty<WeComShiftSegment>());

            if (reported.ContainsKey((punch.UserId, day))) kept.Add(punch);
            else if (punch.ExceptionType.Contains(UnpunchedMark)) continue;
            else if (!observedDays.Contains(day)) kept.Add(punch);
            else
            {
                if (!unreported.TryGetValue((punch.UserId, day), out var times)) unreported[(punch.UserId, day)] = times = new List<DateTime>();
                times.Add(actual);
            }
        }

        return new WeComPunchSelection(kept, unreported
            .OrderBy(x => x.Key.Day).ThenBy(x => x.Key.UserId, StringComparer.Ordinal)
            .Select(x => new WeComUnreportedDay(x.Key.UserId, x.Key.Day, x.Value.Order().ToList()))
            .ToList());
    }

    private const int SecondsPerDay = 86400;
}
