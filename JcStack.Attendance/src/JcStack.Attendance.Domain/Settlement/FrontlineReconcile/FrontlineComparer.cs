using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement.FrontlineReconcile;

/// <summary>系统这边某人某天：排班种类为空表示这天没排班；工时、加班已按一位小数取整。</summary>
/// <param name="Pending">班次与打卡不符还没处理，月汇总整天不计。</param>
/// <param name="OvertimeCounted">当天所在考勤组开了统计加班。</param>
/// <param name="RegularMinutes">当天正班分钟（应出勤扣掉班内加班起算之后的部分），只记加班行时按它拆；0 表示取不到。</param>
/// <param name="WorkdayShiftId">本组这天平时上班的班次；以文员为准落在休息日上时一并排这个班，取不到为空。</param>
/// <param name="HrOverride">HR 在排班里单独给这个人这天排过。</param>
/// <param name="ClerkWorkday">这天的上班是以文员为准一并排上的，系统本来是休息日。</param>
/// <param name="LeaveMinutes">当天各类请假分钟之和，与文员的请假时长比。</param>
/// <param name="WholeDayOvertime">计薪方式开了周六记加班：这个工作日的在岗工时整天记加班、正班为 0（与核算同一个判断）。</param>
/// <param name="OvertimeBasis">这天 HR 的加班核对决定；有决定即加班已定，不再算加班差异。</param>
public sealed record FrontlineOurDay(DayKind? Kind, decimal WorkHours, IReadOnlyCollection<LeaveType> Leaves, int AbsentMinutes, bool Pending,
    decimal OvertimeHours = 0m, bool OvertimeCounted = false, int RegularMinutes = 0, Guid? WorkdayShiftId = null, bool HrOverride = false, bool ClerkWorkday = false, int LeaveMinutes = 0,
    bool WholeDayOvertime = false, OvertimeDecisionBasis? OvertimeBasis = null)
{
    public static readonly FrontlineOurDay None = new(null, 0m, Array.Empty<LeaveType>(), 0, false);
    public bool IsOffDay => !ClerkDayOverride.IsWorkday(Kind);
    public bool IsHoliday => Kind is DayKind.PublicHoliday or DayKind.CompanyHoliday or DayKind.CompensatoryRest;
    /// <summary>系统本来的排班是工作日（以文员为准排上的班不算）。</summary>
    public bool Workday => !IsOffDay && !ClerkWorkday;
}

/// <param name="Ignored">这一项没在对比项里：两边的数照显示，但不算对不上。</param>
public sealed record FrontlineTotal(string Key, string Unit, string TheirText, decimal? Theirs, decimal Ours, bool Ignored = false)
{
    public bool Agree => Ignored || Theirs == Ours;
}

public sealed record FrontlineDayComparison(DateOnly Date, FrontlineCell Cell, FrontlineOurDay Ours, FrontlineDayIssue Issues);

public static class FrontlineComparer
{
    public const string WorkHoursKey = "正班总时长";
    public const string WorkDaysKey = "有正班小时的天数";
    public const string OvertimeKey = "加班总时长";
    public const string LeaveTotalKey = "请假总时长";

    /// <summary>归正班处理的差异：工时、旷工、节假日。</summary>
    public const FrontlineDayIssue RegularIssues = FrontlineDayIssue.Hours | FrontlineDayIssue.Absent | FrontlineDayIssue.Holiday;
    /// <summary>归假勤处理的差异：请假时长与假别。</summary>
    public const FrontlineDayIssue LeaveIssues = FrontlineDayIssue.LeaveDuration | FrontlineDayIssue.PersonalLeave | FrontlineDayIssue.OtherLeave | FrontlineDayIssue.ClerkLeaveMissing;

    /// <summary>文员表里算请假的符号：事假、调休、司龄假。</summary>
    private const ClerkMarks LeaveMarks = ClerkMarks.PersonalLeave | ClerkMarks.CompensatoryLeave | ClerkMarks.SeniorityLeave;

    private static (decimal? Hours, decimal? Overtime) Effective(FrontlineCell cell, decimal overtime, FrontlineOurDay day)
        => ClerkDayOverride.Interpret(cell.Hours, overtime, !day.IsOffDay, day.RegularMinutes, day.WorkHours, day.WholeDayOvertime);

    /// <summary>这一格能不能以文员为准、套用什么、要不要一并排上班；与核算时套用的是同一个判断。</summary>
    /// <param name="adoptOvertime">采用文员的加班行；不采用时加班照系统。</param>
    /// <param name="keepSystemLeaveType">系统当天有请假时假别照系统、只调时长。</param>
    public static ClerkChoice ClerkChoice(FrontlineCell cell, decimal overtime, FrontlineOurDay day, bool adoptOvertime = true, bool keepSystemLeaveType = false)
        => new ClerkDayOverride(cell.Hours, cell.Marks, overtime, Guid.Empty, AdoptOvertime: adoptOvertime, KeepSystemLeaveType: keepSystemLeaveType).Choose(new ClerkDaySystem(day.Kind != null, day.Workday,
            day.OvertimeCounted, day.RegularMinutes, day.WorkHours, day.WorkdayShiftId, day.HrOverride, day.LeaveMinutes > 0, day.WholeDayOvertime && day.Workday));

    public static decimal Round(decimal hours) => ClerkDayOverride.Round(hours);

    /// <summary>文员这天折出的加班（小时，一位小数），与逐日比对同一个口径；本组这天不统计加班时为空。</summary>
    public static decimal? ClerkOvertime(FrontlineCell cell, decimal overtime, FrontlineOurDay day)
        => day.OvertimeCounted ? Round(Effective(cell, overtime, day).Overtime ?? 0m) : null;

    /// <summary>月合计：正班总时长与天数按每天的格子数（表里的合计列是公式，可能是 #REF!）；假别取合计列。
    /// 本人所在组统计加班时加一行加班总时长：统计加班的天文员加班行之和（正班记在加班行的天不计）对系统周期加班。
    /// 请假总时长一行（表里各假别合计列之和对系统当月各类请假之和）总是给出，供逐人逐天的请假合计列显示；合计列全空时按逐日请假符号折算。
    /// 每一行只在对应的对比项勾上时才比，没勾的照显示但不算对不上。</summary>
    public static List<FrontlineTotal> CompareTotals(FrontlinePerson clerk, IReadOnlyDictionary<DateOnly, FrontlineOurDay> ours, int ourWorkMinutes, int ourOvertimeMinutes,
        IReadOnlyList<LeaveTypeMinutes> ourLeaves, FrontlineCompareItems items = FrontlineCompareItems.All)
    {
        var days = clerk.Days.Select(d => (Cell: d.Value, Overtime: clerk.OvertimeOn(d.Key), Ours: ours.GetValueOrDefault(d.Key) ?? FrontlineOurDay.None)).ToList();
        var hours = days.Select(d => Effective(d.Cell, d.Overtime, d.Ours).Hours ?? 0m).ToList();
        var their = hours.Sum();
        var totals = new List<FrontlineTotal>
        {
            new(WorkHoursKey, "小时", their.ToString("0.##"), Round(their), Round(ourWorkMinutes / 60m), !items.HasFlag(FrontlineCompareItems.RegularHours)),
            new(WorkDaysKey, "天", hours.Count(h => h > 0).ToString(), hours.Count(h => h > 0), ours.Values.Count(d => d.WorkHours > 0 && !d.Pending), !items.HasFlag(FrontlineCompareItems.WorkDays))
        };
        if (ours.Values.Any(d => d.OvertimeCounted))
        {
            var theirOvertime = days.Where(d => d.Ours.OvertimeCounted).Sum(d => Effective(d.Cell, d.Overtime, d.Ours).Overtime ?? 0m);
            totals.Add(new FrontlineTotal(OvertimeKey, "小时", theirOvertime.ToString("0.##"), Round(theirOvertime), Round(ourOvertimeMinutes / 60m), !items.HasFlag(FrontlineCompareItems.Overtime)));
        }
        var columns = FrontlineLeaveColumns.All.Where(c => clerk.Leaves.ContainsKey(c.Key)).ToList();
        if (columns.Count > 0)
        {
            var cells = columns.Select(c => clerk.Leaves[c.Key]).ToList();
            decimal? theirLeave = cells.All(c => c.Hours.HasValue) ? cells.Sum(c => c.Hours!.Value) : null;
            // 文员只在格子里标请假符号、合计列一个没填时，0 不是「没请假」；按逐日符号折出来，与逐日比对同一个口径
            if (cells.All(c => string.IsNullOrWhiteSpace(c.Text)))
            {
                var marked = days.Sum(d => ClerkLeaveHours(d.Cell, d.Overtime, d.Ours) ?? 0m);
                if (marked > 0) theirLeave = marked;
            }
            totals.Add(new FrontlineTotal(LeaveTotalKey, "小时", theirLeave?.ToString("0.##") ?? string.Join(" + ", cells.Select(c => c.Text)),
                theirLeave is { } t ? Round(t) : null, Round(ourLeaves.Sum(l => l.Minutes) / 60m), Ignored: !items.HasFlag(FrontlineCompareItems.LeaveDuration)));
        }
        foreach (var (key, type) in columns)
        {
            var cell = clerk.Leaves[key];
            var minutes = ourLeaves.Where(l => l.LeaveType == type).Sum(l => l.Minutes);
            totals.Add(new FrontlineTotal(key, "小时", cell.Text, cell.Hours is { } h ? Round(h) : null, Round(minutes / 60m), !items.HasFlag(FrontlineCompareItems.LeaveType)));
        }
        return totals;
    }

    /// <summary>逐日比：只返回对不上的天，原因按位组合。符号与系统概念的对应见 spec D1155。</summary>
    public static List<FrontlineDayComparison> CompareDays(FrontlinePerson clerk, IReadOnlyDictionary<DateOnly, FrontlineOurDay> ours, FrontlineCompareItems items = FrontlineCompareItems.All)
    {
        var result = new List<FrontlineDayComparison>();
        foreach (var (date, cell) in clerk.Days.OrderBy(d => d.Key))
        {
            var day = ours.GetValueOrDefault(date) ?? FrontlineOurDay.None;
            var issues = Issues(cell, day, clerk.OvertimeOn(date), items);
            if (issues != FrontlineDayIssue.None) result.Add(new FrontlineDayComparison(date, cell, day, issues));
        }
        return result;
    }

    public static FrontlineDayIssue Issues(FrontlineCell cell, FrontlineOurDay day, decimal overtime = 0m, FrontlineCompareItems items = FrontlineCompareItems.All)
    {
        var issues = FrontlineDayIssue.None;
        var (hours, ourOvertime) = Effective(cell, overtime, day);
        // 只写「/」（正常）没写小时数的，工时没法比
        var hoursGiven = hours.HasValue || !cell.Marks.HasFlag(ClerkMarks.Normal);
        if (items.HasFlag(FrontlineCompareItems.RegularHours) && hoursGiven && Round(hours ?? 0m) != day.WorkHours) issues |= FrontlineDayIssue.Hours;
        var present = ClerkDayOverride.PresentHours(cell.Hours, overtime, !day.IsOffDay, day.RegularMinutes, day.WorkHours, day.WholeDayOvertime);
        if (items.HasFlag(FrontlineCompareItems.LeaveDuration) && LeaveDurationDiffers(cell, day, present)) issues |= FrontlineDayIssue.LeaveDuration;
        if (items.HasFlag(FrontlineCompareItems.LeaveDuration) && ClerkLeaveMissing(cell, day, present)) issues |= FrontlineDayIssue.ClerkLeaveMissing;
        if (items.HasFlag(FrontlineCompareItems.LeaveType))
        {
            if (cell.Marks.HasFlag(ClerkMarks.PersonalLeave) && !day.Leaves.Contains(LeaveType.Personal)) issues |= FrontlineDayIssue.PersonalLeave;
            var otherLeave = cell.Marks.HasFlag(ClerkMarks.SeniorityLeave) || (cell.Marks.HasFlag(ClerkMarks.CompensatoryLeave) && !day.IsOffDay);
            if (otherLeave && day.Leaves.Count == 0) issues |= FrontlineDayIssue.OtherLeave;
        }
        if (items.HasFlag(FrontlineCompareItems.Holiday) && cell.Marks.HasFlag(ClerkMarks.Holiday) && !day.IsHoliday) issues |= FrontlineDayIssue.Holiday;
        var clerkPresent = present > 0 || cell.Marks.HasFlag(ClerkMarks.Normal);
        if (items.HasFlag(FrontlineCompareItems.Absent)
            && ((cell.Marks.HasFlag(ClerkMarks.Absent) && day.AbsentMinutes == 0) || (day.AbsentMinutes > 0 && clerkPresent && !cell.Marks.HasFlag(ClerkMarks.Absent))))
            issues |= FrontlineDayIssue.Absent;
        // 加班已在加班核对里定过的天，以那个决定为准，不再列为差异
        if (items.HasFlag(FrontlineCompareItems.Overtime) && day.OvertimeCounted && day.OvertimeBasis == null && ourOvertime is { } theirOvertime && Round(theirOvertime) != day.OvertimeHours) issues |= FrontlineDayIssue.Overtime;
        return issues;
    }

    /// <summary>请假时长：文员请假 = 当天正班时长 − 文员在岗小时（只写符号即整天），系统请假 = 当天各类请假之和，各按一位小数比；
    /// 只在文员写了请假符号时比，文员请了假而系统没有也算对不上；文员没写请假符号的天由工时比较覆盖，不另记。调休落在休息日照旧算对上（文员把休息日标成调休）。</summary>
    private static bool LeaveDurationDiffers(FrontlineCell cell, FrontlineOurDay day, decimal present)
    {
        if (ClerkLeaveHours(cell, day, present) is not { } theirs) return false;
        if (day.LeaveMinutes == 0) return true;
        return Round(theirs) != Round(day.LeaveMinutes / 60m);
    }

    /// <summary>系统工作日有请假、文员没写请假符号：一律算文员没记，在岗小时正好扣掉了假的也算（正班对得上，假没记）。休息日按自然日计的假不算；写了公假、节假日或旷工的，按在岗小时折出的请假与系统不同才算。</summary>
    private static bool ClerkLeaveMissing(FrontlineCell cell, FrontlineOurDay day, decimal present)
    {
        if ((cell.Marks & LeaveMarks) != ClerkMarks.None || day.LeaveMinutes == 0 || day.IsOffDay) return false;
        if ((cell.Marks & (ClerkMarks.PublicLeave | ClerkMarks.Holiday | ClerkMarks.Absent)) == ClerkMarks.None) return true;
        return Round(Math.Max(0m, day.RegularMinutes / 60m - present)) != Round(day.LeaveMinutes / 60m);
    }

    /// <summary>文员这天的请假小时：当天正班时长 − 文员在岗小时（只写符号即整天）；没写请假符号、或调休落在休息日时为空。</summary>
    private static decimal? ClerkLeaveHours(FrontlineCell cell, FrontlineOurDay day, decimal present)
    {
        var marks = cell.Marks & LeaveMarks;
        if (marks == ClerkMarks.None || (marks == ClerkMarks.CompensatoryLeave && day.IsOffDay)) return null;
        return Math.Max(0m, day.RegularMinutes / 60m - present);
    }

    /// <summary>文员这天折出的请假小时（与请假时长比对同一口径）；没写请假符号、或调休落在休息日时为空。</summary>
    public static decimal? ClerkLeaveHours(FrontlineCell cell, decimal overtime, FrontlineOurDay day)
        => ClerkLeaveHours(cell, day, ClerkDayOverride.PresentHours(cell.Hours, overtime, !day.IsOffDay, day.RegularMinutes, day.WorkHours, day.WholeDayOvertime));
}

/// <summary>催补假单：文员记了请假、系统这天一点请假都没有——员工没提假单，要催补。时长或假别对不上而系统有假单的不在里面。</summary>
public static class FrontlineLeaveChase
{
    public static bool Missing(FrontlineDayIssue issues, int systemLeaveMinutes)
        => (issues & FrontlineComparer.LeaveIssues) != 0 && systemLeaveMinutes == 0;
}
