using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Timing;
using Volo.Abp;

namespace JcStack.Attendance.Schedule;

public static class ScheduleGenerator
{
    /// <summary>当天管辖该员工的考勤组。先把当天有效、且指向仍然存在的组的分配筛出来，再按优先级 Manual &gt; WeComRule &gt; Roster &gt; TagRule &gt; DepartmentRule 选，
    /// 同来源多条取 EffectiveDate 最近、Id 最小。标签压部门：标签是显式挑出来的人群，比「碰巧在这个部门」更具体。
    /// 企微规则分配按企微所属规则逐日生成，以企微为准，压过花名册；花名册是 HR 指定的考勤组，只让位于人工调整与企微规则。一条都没有时由默认组管辖；默认组也没有则视为无组管辖，当天不该有排班行。</summary>
    public static (AttendanceGroup Group, EmployeeAssignment? Assignment, AssignmentSource Source)? ResolveGroup(
        DateOnly date, IReadOnlyList<EmployeeAssignment> assignments, Guid? defaultGroupId, IReadOnlyDictionary<Guid, AttendanceGroup> groups)
    {
        // 组是否停用不参与解析：停用的语义是「不能再往里分配人」，由写入侧把关，生成只按分配的生效区间走。
        // 生成侧再滤一次停用组，效果只是把停用前那段历史排班删掉。组被删掉时无组可用，仍然不出行。
        // 传进来的 groups 必须与地平线窗口的口径一致（同样不看停用），否则缺口永不收敛
        var active = assignments
            .Where(a => a.IsActiveOn(date) && groups.ContainsKey(a.AttendanceGroupId))
            .ToList();
        var chosen = PickBySource(active);

        if (chosen != null) return (groups[chosen.AttendanceGroupId], chosen, chosen.Source);
        if (defaultGroupId.HasValue && groups.TryGetValue(defaultGroupId.Value, out var fallback))
            return (fallback, null, AssignmentSource.DefaultGroup);
        return null;
    }

    /// <summary>从已筛好的当天有效分配里按来源优先级 Manual &gt; WeComRule &gt; Roster &gt; TagRule &gt; DepartmentRule 取一条。</summary>
    public static EmployeeAssignment? PickBySource(IReadOnlyList<EmployeeAssignment> active)
        => Pick(active, AssignmentSource.Manual)
        ?? Pick(active, AssignmentSource.WeComRule)
        ?? Pick(active, AssignmentSource.Roster)
        ?? Pick(active, AssignmentSource.TagRule)
        ?? Pick(active, AssignmentSource.DepartmentRule);

    private static EmployeeAssignment? Pick(IEnumerable<EmployeeAssignment> assignments, AssignmentSource source)
        => assignments.Where(a => a.Source == source).OrderByDescending(a => a.EffectiveDate).ThenBy(a => a.Id).FirstOrDefault();

    private static DayKind DayKindOf(ScheduleOverrideKind kind) => kind switch
    {
        ScheduleOverrideKind.RestDay => DayKind.RestDay,
        ScheduleOverrideKind.PaidRestDay => DayKind.PaidRestDay,
        _ => DayKind.ScheduledWorkday
    };

    /// <summary>只按考勤组的规律看这一天是什么日：组的例外排班 &gt; 节假日日历 &gt; 工作模式，与 <see cref="Resolve"/> 同一先后。
    /// 不看个人的例外排班，供员工不在职、没有排班行的日子用。</summary>
    public static DayKind GroupDayKind(AttendanceGroup group, DateOnly? anchorDate, DateOnly date, IReadOnlyList<ScheduleOverride> groupOverrides, HolidayCalendar? calendar)
    {
        var groupOverride = groupOverrides.FirstOrDefault(o => o.Scope == ScheduleOverrideScope.AttendanceGroup && o.TargetId == group.Id && o.Date == date);
        if (groupOverride != null) return DayKindOf(groupOverride.Kind);
        switch (calendar?.FindEntry(date)?.Type)
        {
            case HolidayEntryType.Public: return DayKind.PublicHoliday;
            case HolidayEntryType.Company: return DayKind.CompanyHoliday;
            case HolidayEntryType.RestCompensation: return DayKind.CompensatoryRest;
            case HolidayEntryType.WorkdayCompensation: return DayKind.ScheduledWorkday;
        }
        return group.WorkPattern.ShiftIdOn(date, anchorDate).HasValue ? DayKind.ScheduledWorkday : DayKind.RestDay;
    }

    public static ScheduleDecision? Resolve(ScheduleInput input)
    {
        var date = input.Date;

        if (ResolveGroup(date, input.Assignments, input.DefaultGroupId, input.Groups) is not { } resolved) return null;
        var (resolvedGroup, chosen, source) = resolved;
        // 组和班次都按当天生效的那一版取：改规则只影响生效日之后，补排历史仍按当时的规则
        var group = resolvedGroup.AsOf(date);
        var groupId = group.Id;

        var patternShiftId = group.WorkPattern.ShiftIdOn(date, chosen?.AnchorDate);

        var empOv = input.EmployeeOverrides.FirstOrDefault(o => o.Scope == ScheduleOverrideScope.Employee && o.TargetId == input.EmployeeId && o.Date == date);
        var grpOv = input.GroupOverrides.FirstOrDefault(o => o.Scope == ScheduleOverrideScope.AttendanceGroup && o.TargetId == groupId && o.Date == date);
        if (empOv != null) return FromOverride(empOv, ScheduleDecidedBy.EmployeeOverride);
        if (grpOv != null) return FromOverride(grpOv, ScheduleDecidedBy.GroupOverride);

        // 组绑定了日历代码就按代码取；没绑定用当年默认日历
        var calendar = group.HolidayCalendarCode != null ? input.Calendars.GetValueOrDefault(group.HolidayCalendarCode) : input.DefaultCalendar;
        if (calendar != null)
        {
            var entry = calendar.FindEntry(date);
            if (entry != null)
            {
                switch (entry.Type)
                {
                    case HolidayEntryType.Public: return Build(DayKind.PublicHoliday, null, ScheduleDecidedBy.HolidayCalendar);
                    case HolidayEntryType.Company: return Build(DayKind.CompanyHoliday, null, ScheduleDecidedBy.HolidayCalendar);
                    case HolidayEntryType.RestCompensation: return Build(DayKind.CompensatoryRest, null, ScheduleDecidedBy.HolidayCalendar);
                    case HolidayEntryType.WorkdayCompensation:
                        return BuildWorkday(group.WorkPattern.WorkdayShiftIdOn(date, chosen?.AnchorDate), ScheduleDecidedBy.HolidayCalendar);
                }
            }
        }

        return patternShiftId.HasValue ? BuildWorkday(patternShiftId, ScheduleDecidedBy.Pattern) : Build(DayKind.RestDay, null, ScheduleDecidedBy.Pattern);

        ScheduleDecision FromOverride(ScheduleOverride ov, ScheduleDecidedBy by)
        {
            if (ov.Kind != ScheduleOverrideKind.ScheduledWorkday) return Build(DayKindOf(ov.Kind), null, by);
            if (ov.ShiftId == null && group.ShiftMatch != null) return BuildWorkday(null, by);
            var shiftId = ov.ShiftId ?? patternShiftId ?? (by == ScheduleDecidedBy.EmployeeOverride ? FollowGroupWorkdayShiftId() : null) ?? throw new BusinessException(AttendanceErrorCodes.ScheduleOverrideShiftRequired).WithData("Date", date).WithData("EmployeeId", input.EmployeeId);
            return Build(DayKind.ScheduledWorkday, shiftId, by);
        }

        // 按员工排上班而不指定班次＝随考勤组：按这一天所在的组与版本取工作日班次，规律上是休息日也一样，换组、换版本前的日子不会套上新班次。
        // 循环排班没有「工作日班次」可言，仍要求指定
        Guid? FollowGroupWorkdayShiftId()
            => group.WorkPattern.Type == WorkPatternType.Cycle ? null : group.WorkPattern.WorkdayShiftIdOn(date, chosen?.AnchorDate);

        // 组配了班次匹配时，没有指定班次的工作日按当天证据挑班次；否则沿用传入的班次
        ScheduleDecision BuildWorkday(Guid? shiftId, ScheduleDecidedBy by)
        {
            if (group.ShiftMatch == null) return Build(DayKind.ScheduledWorkday, shiftId, by);
            var defaultShiftId = group.WorkPattern.ShiftId!.Value;
            if (!input.Shifts.TryGetValue(defaultShiftId, out var defaultShift))
                throw new BusinessException(AttendanceErrorCodes.ShiftNotFound).WithData("ShiftId", defaultShiftId);
            var matched = ShiftMatcher.Match(date, group.ShiftMatch, defaultShift, input.Shifts, input.MatchEvidence ?? MatchEvidence.Empty,
                PreviousShiftEndLocal(input.PreviousDay, date.AddDays(-1), input.Shifts));
            return Build(DayKind.ScheduledWorkday, matched.ShiftId, matched.DecidedBy) with
            {
                MatchedCheckInUtc = matched.MatchedCheckInLocal is { } checkIn ? LocalTime.ToUtc(checkIn, input.TenantTimeZone) : null
            };
        }

        ScheduleDecision Build(DayKind kind, Guid? shiftId, ScheduleDecidedBy by)
        {
            Shift? shift = null;
            if (shiftId.HasValue && !input.Shifts.TryGetValue(shiftId.Value, out shift))
                throw new BusinessException(AttendanceErrorCodes.ShiftNotFound).WithData("ShiftId", shiftId.Value);
            var (start, end) = Window(date, shift?.AsOf(date), input.TenantTimeZone, input.WindowToleranceHours);
            return new ScheduleDecision(kind, groupId, shiftId, source, by, start, end);
        }
    }

    /// <summary>前一天真有班（不是挂起、靠单据或默认占位的班次）时，它末段结束的租户本地时刻；自由打卡没有班段，不算。</summary>
    public static DateTime? PreviousShiftEndLocal(ScheduleDecision? previous, DateOnly previousDate, IReadOnlyDictionary<Guid, Shift> shifts)
    {
        if (previous?.ShiftId is not { } shiftId || IsPlaceholderShift(previous) || !shifts.TryGetValue(shiftId, out var shift)) return null;
        var asOf = shift.AsOf(previousDate);
        return asOf.Type == ShiftType.Free ? null : previousDate.ToDateTime(TimeOnly.MinValue) + asOf.LastSegmentEnd;
    }

    /// <summary>按打卡匹配时没有上班卡、班次只是默认占位的日子：挂起、靠单据定、或只凭下班卡按默认班次判的。</summary>
    public static bool IsPlaceholderShift(ScheduleDecision day)
        => day.DecidedBy is ScheduleDecidedBy.MatchPending or ScheduleDecidedBy.MatchedByRequest or ScheduleDecidedBy.MatchedByDefault;

    /// <summary>班次配了最早 / 最晚可打卡时刻就用它（自由打卡也一样），否则退回 [首段开始 − 容差, 末段结束 + 容差]；休息日与没配窗口的自由打卡取自然日。均按租户时区转 UTC。</summary>
    public static (DateTime StartUtc, DateTime EndUtc) Window(DateOnly date, Shift? shift, TimeZoneInfo tz, int toleranceHours)
    {
        var baseLocal = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var (s, e) = shift?.PunchWindowStart is { } windowStart
            ? (windowStart, shift.PunchWindowEnd!.Value)
            : shift == null || shift.Type == ShiftType.Free
                ? (TimeSpan.Zero, TimeSpan.FromHours(24))
                : (shift.FirstSegmentStart - TimeSpan.FromHours(toleranceHours), shift.LastSegmentEnd + TimeSpan.FromHours(toleranceHours));
        return (LocalTime.ToUtc(baseLocal + s, tz), LocalTime.ToUtc(baseLocal + e, tz));
    }
}
