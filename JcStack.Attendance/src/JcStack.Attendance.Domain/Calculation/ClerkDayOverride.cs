using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Calculation;

/// <summary>HR 选了以文员表为准的一天，记的是文员那一格原样（正班行、符号、加班行）；怎么落到当天结果要看当天是不是排班工作日、所在组统计不统计加班，见 <see cref="Resolve"/>。</summary>
/// <param name="Overtime">文员这天加班行的小时数，没写为 0。</param>
/// <param name="CorrectionId">来自哪条纠正；按假记的那天，请假明细用它当单据编号。</param>
/// <param name="AdoptOvertime">是否采用文员的加班；不采用时只取正班行与符号，加班照系统。</param>
/// <param name="KeepSystemLeaveType">按符号记假时假别照系统：系统当天有请假就按原比例把时长调成文员的，没有才用文员写的假别。</param>
public sealed record ClerkDayOverride(decimal? Hours, ClerkMarks Marks, decimal Overtime, Guid CorrectionId, bool AdoptOvertime = true, bool KeepSystemLeaveType = false)
{
    public static bool IsWorkday(DayKind? kind) => kind == DayKind.ScheduledWorkday;

    /// <summary>文员按 0.1 小时记，系统一侧按一位小数取整后比：是显示精度，不是业务容差。</summary>
    public static decimal Round(decimal hours) => Math.Round(hours, 1, MidpointRounding.AwayFromZero);

    /// <summary>当天的正班分钟，是只记加班行的工作日的拆分点：所在组统计加班、班次的加班起算时刻落在班内时，起算之后那段班内时间（扣休息）本来就记加班，要从应出勤里扣掉；
    /// 其余情况等于应出勤。取不到应出勤（0）仍为 0。</summary>
    public static int RegularMinutes(Shift? shift, EmployeeDaySchedule schedule, bool overtimeCounted, TimeZoneInfo timeZone, int scheduledMinutes)
    {
        if (!overtimeCounted || scheduledMinutes <= 0 || shift is not { Type: not ShiftType.Free, OvertimeStartTime: { } start }) return scheduledMinutes;
        var timeline = DayTimeline.Build(schedule, shift, TimeSpan.FromHours(12), timeZone, 0);
        if (timeline == null) return scheduledMinutes;
        var inShift = timeline.SegmentSet.Subtract(timeline.RestSet).Intersect(new UtcInterval(LocalTime.ToUtc(schedule.Date, start, timeZone), DateTime.MaxValue)).TotalMinutes;
        return Math.Max(0, scheduledMinutes - inShift);
    }

    /// <summary>这一格的正班与加班怎么读，比对与以文员为准共用这一个判断：
    /// 系统按计薪方式把这个工作日整天记加班（<paramref name="wholeDayOvertime"/>）时，文员正班行与加班行之和都是加班、正班为 0，写在哪一行都一样；
    /// 其余排班工作日正班行空、只记加班行的，按当天正班分钟（见 <see cref="RegularMinutes"/>）拆开，不超过的是正班、超出的是加班，取不到（0）时整行当正班；
    /// 正班加加班行正好等于系统工时的（周六文员整天记在加班行），整体当正班；其余天正班取正班行、加班取加班行。
    /// 加班为空表示整行当了正班，这天没有可比、可记的加班。</summary>
    public static (decimal? Regular, decimal? Overtime) Interpret(decimal? hours, decimal overtime, bool workday, int regularMinutes, decimal systemHours, bool wholeDayOvertime = false)
    {
        if (workday && wholeDayOvertime && (hours > 0 || overtime > 0)) return (0m, (hours ?? 0m) + overtime);
        if (workday && hours == null && overtime > 0)
        {
            if (regularMinutes <= 0) return (overtime, null);
            var regular = Math.Min(overtime, regularMinutes / 60m);
            return (regular, overtime - regular);
        }
        if (overtime > 0 && Round((hours ?? 0m) + overtime) == systemHours) return ((hours ?? 0m) + overtime, null);
        return (hours, overtime);
    }

    /// <summary>文员这天在岗的小时：平日是采用的正班，整天记加班的天是两行之和。带请假、旷工符号时，剩下的时长 = 正班时长 − 它。</summary>
    public static decimal PresentHours(decimal? hours, decimal overtime, bool workday, int regularMinutes, decimal systemHours, bool wholeDayOvertime = false)
    {
        var (regular, rowOvertime) = Interpret(hours, overtime, workday, regularMinutes, systemHours, wholeDayOvertime);
        return (regular ?? 0m) + (workday && wholeDayOvertime ? rowOvertime ?? 0m : 0m);
    }

    /// <summary>加班行有没有参与采用的正班或在岗时长：正班行空按加班行拆出正班，正班加加班行正好等于系统工时整体当正班，或整天记加班的天加班行算进在岗。判断与 <see cref="Interpret"/> 同源。</summary>
    public static bool OvertimeFeedsRegular(decimal? hours, decimal overtime, bool workday, int regularMinutes, decimal systemHours, bool wholeDayOvertime = false)
        => workday && wholeDayOvertime ? overtime > 0 : Interpret(hours, overtime, workday, regularMinutes, systemHours).Regular != hours;

    /// <summary>落到当天结果的值；这一格不能以文员为准时为空。司龄假 ◎、公假 ◇ 系统还没有对应的假别，法定节假日 ▲ 要改的是节假日日历或排班，
    /// 正常 /、迟到 ∪、早退 ∩ 和空格都没给出能记的数字，这些都不能直接套用，只能纠正系统或以系统为准。
    /// 有正班小时又只带事假、调休或旷工一个符号的，小时记工时、剩下的记这一项；休息日只写这几个符号、没有正班小时的没有意义。</summary>
    /// <param name="systemHours">系统当天工时（一位小数），判断正班加加班行是否正好等于它。</param>
    /// <param name="systemHasLeave">系统当天有请假；假别照系统时，司龄假这类系统没有假别的符号只在这时能套用。</param>
    /// <param name="wholeDayOvertime">系统把这个工作日整天记加班（计薪方式的周六记加班）：文员两行之和记加班，工时记 0。</param>
    public ClerkDayEffect? Resolve(bool workday, bool overtimeCounted, int regularMinutes, decimal systemHours, bool systemHasLeave = false, bool wholeDayOvertime = false)
    {
        var wholeDay = workday && wholeDayOvertime;
        var (regular, rowOvertime) = Interpret(Hours, Overtime, workday, regularMinutes, systemHours, wholeDay);
        var onDutyOvertime = wholeDay ? rowOvertime ?? 0m : 0m;
        decimal? overtime = overtimeCounted && AdoptOvertime ? rowOvertime ?? 0m : null;
        var (leave, absent, systemLeave) = Remainder;
        if (systemLeave && !systemHasLeave) return null;
        var marked = leave != null || absent || systemLeave;
        if (regular is >= 0)
            return marked && !(workday || regular > 0) ? null
                : new ClerkDayEffect(regular.Value, marked ? leave : null, marked && absent, overtime, CorrectionId, KeepSystemLeaveType, regularMinutes, marked && systemLeave, onDutyOvertime);
        if (marked) return workday ? new ClerkDayEffect(0m, leave, absent, overtime, CorrectionId, KeepSystemLeaveType, regularMinutes, systemLeave, onDutyOvertime) : null;
        return (Marks & ~(ClerkMarks.Late | ClerkMarks.EarlyLeave)) == ClerkMarks.None && overtime > 0 ? new ClerkDayEffect(0m, null, false, overtime, CorrectionId, RegularMinutes: regularMinutes) : null;
    }

    /// <summary>这一格只能按系统当天的假别记（假别照系统、只写了司龄假）：系统当天没有请假时套用不了。</summary>
    public bool NeedsSystemLeave => Remainder.SystemLeave;

    /// <summary>格子里只有事假、调休或旷工一个符号时（迟到、早退不算），剩下的时长记成什么；假别照系统时只写司龄假的，剩下的按系统当天的假别记。</summary>
    private (LeaveType? Leave, bool Absent, bool SystemLeave) Remainder => (Marks & ~(ClerkMarks.Late | ClerkMarks.EarlyLeave)) switch
    {
        ClerkMarks.PersonalLeave => (LeaveType.Personal, false, false),
        ClerkMarks.CompensatoryLeave => (LeaveType.CompensatoryTime, false, false),
        ClerkMarks.Absent => (null, true, false),
        ClerkMarks.SeniorityLeave when KeepSystemLeaveType => (null, false, true),
        _ => (null, false, false)
    };

    /// <summary>这一格能不能以文员为准、要不要一并排上班。比对页的「能否以文员为准」与提交时的校验都走这里。</summary>
    public ClerkChoice Choose(ClerkDaySystem day)
    {
        if (!day.HasSchedule) return ClerkChoice.Refused(ClerkChoiceUnavailable.NoSchedule);
        var effect = Resolve(day.Workday, day.OvertimeCounted, day.RegularMinutes, day.WorkHours, day.HasLeave, day.WholeDayOvertime);
        if (effect == null)
            return ClerkChoice.Refused(day.Workday ? ClerkChoiceUnavailable.Cell
                : Remainder is not (null, false, false) ? ClerkChoiceUnavailable.MarksOnOffDay
                : Hours == null && Overtime > 0 && (Marks & ~(ClerkMarks.Late | ClerkMarks.EarlyLeave)) == ClerkMarks.None
                    ? !day.OvertimeCounted ? ClerkChoiceUnavailable.OvertimeNotCounted : !AdoptOvertime ? ClerkChoiceUnavailable.OvertimeIgnored : ClerkChoiceUnavailable.Cell
                : ClerkChoiceUnavailable.Cell);
        // 系统没排班的天文员记了正班：一并排上本组平时的班，这天才算出勤、才不再是「没排班有打卡」
        if (day.Workday || effect.Hours <= 0) return new ClerkChoice(effect, ClerkChoiceUnavailable.None, null);
        if (day.HrOverride) return ClerkChoice.Refused(ClerkChoiceUnavailable.ScheduleOverridden);
        return day.WorkdayShiftId is { } shiftId
            ? new ClerkChoice(effect, ClerkChoiceUnavailable.None, shiftId)
            : ClerkChoice.Refused(ClerkChoiceUnavailable.NoWorkdayShift);
    }
}

/// <summary>以文员为准落到当天的值：<paramref name="Hours"/> 记工时；带事假、调休符号的剩下时长（正班时长 − 工时，与比对同一个口径）记这类假，带旷工符号的记旷工；
/// 两者都没有时请假、旷工照系统，只是与工时合计不超过应出勤。</summary>
/// <param name="Overtime">当天加班小时；为空表示这天不统计加班，加班照系统。</param>
/// <param name="CorrectionId">来自哪条纠正；按假记的那天，请假明细用它当单据编号。</param>
/// <param name="KeepSystemLeaveType">记假时系统当天有请假的，假别照系统、按原比例调成剩下的时长，<paramref name="LeaveType"/> 只在系统没有请假时用。</param>
/// <param name="RegularMinutes">当天正班分钟（见 <see cref="ClerkDayOverride.RegularMinutes"/>），带符号时剩下的时长按它算。</param>
/// <param name="SystemLeaveOnly">剩下的时长只能按系统当天的假别记（司龄假这类系统没有的假别）。</param>
/// <param name="OnDutyOvertime">整天记加班的天文员在岗的小时（两行之和）；它不进工时，但算在岗，剩下的请假、旷工时长要扣掉它。其余天为 0。</param>
public sealed record ClerkDayEffect(decimal Hours, LeaveType? LeaveType, bool Absent, decimal? Overtime, Guid CorrectionId, bool KeepSystemLeaveType = false, int RegularMinutes = 0,
    bool SystemLeaveOnly = false, decimal OnDutyOvertime = 0m);

/// <summary>判断能否以文员为准时要看的系统这一天。</summary>
/// <param name="HasSchedule">系统这天有排班行；没有时核算不会生成这一天。</param>
/// <param name="Workday">系统本来的排班是不是工作日；以文员为准排上的班不算。</param>
/// <param name="WorkHours">系统当天工时（一位小数）。</param>
/// <param name="WorkdayShiftId">本组这天平时上班的班次，与统计休息日加班用的是同一个；取不到为空。</param>
/// <param name="HrOverride">HR 在排班里单独给这个人这天排过（不是以文员为准排上的）。</param>
/// <param name="HasLeave">系统当天有请假。</param>
/// <param name="WholeDayOvertime">系统把这个工作日整天记加班（计薪方式的周六记加班）。</param>
public sealed record ClerkDaySystem(bool HasSchedule, bool Workday, bool OvertimeCounted, int RegularMinutes, decimal WorkHours, Guid? WorkdayShiftId, bool HrOverride, bool HasLeave = false,
    bool WholeDayOvertime = false);

/// <param name="WorkdayShiftId">不为空时，以文员为准要一并给这天排上这个班。</param>
public sealed record ClerkChoice(ClerkDayEffect? Effect, ClerkChoiceUnavailable Unavailable, Guid? WorkdayShiftId)
{
    public static ClerkChoice Refused(ClerkChoiceUnavailable reason) => new(null, reason, null);
}
