using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Policy;

/// <summary>这次改动里有哪些会改变核算或排班结果。返回的是文案键后缀，空列表即只改了名称一类的展示字段。
/// 判罚阶梯四项合成一个 "AbsenceLadder"、班次时段合成一个 "Segments"：HR 读的是「改了什么规则」，
/// 不是「改了哪个列」。</summary>
public static class CalculationAffectingFields
{
    public static IReadOnlyList<string> For(AttendanceGroup group, CreateUpdateAttendanceGroupDto dto)
    {
        var changed = new List<string>();
        if (!SameWorkPattern(group.WorkPattern, dto.WorkPattern)) changed.Add("WorkPattern");
        if (group.HolidayCalendarCode != dto.HolidayCalendarCode) changed.Add("HolidayCalendar");
        if (group.LateAbsenceGraceMinutes != dto.LateAbsenceGraceMinutes
            || group.LateAbsenceStepMinutes != dto.LateAbsenceStepMinutes
            || group.EarlyLeaveAbsenceGraceMinutes != dto.EarlyLeaveAbsenceGraceMinutes
            || group.EarlyLeaveAbsenceStepMinutes != dto.EarlyLeaveAbsenceStepMinutes) changed.Add("AbsenceLadder");
        if (!SameShiftMatch(group.ShiftMatch, dto.ShiftMatch)) changed.Add("ShiftMatch");
        if (!SameOvertimeRules(group.OvertimeRules, dto.OvertimeRules)) changed.Add("OvertimeRules");
        if (group.MonthlyOvertimeCapMinutes != dto.MonthlyOvertimeCapMinutes) changed.Add("MonthlyOvertimeCap");
        if (group.OvertimeEnabled != dto.OvertimeEnabled) changed.Add("OvertimeEnabled");
        if (group.GenerateIssues != dto.GenerateIssues) changed.Add("GenerateIssues");
        if (dto.SettlementMode.HasValue && group.SettlementMode != dto.SettlementMode.Value) changed.Add("SettlementMode");
        if (group.MakeupDeadlineHours != dto.MakeupDeadlineHours) changed.Add("MakeupDeadline");
        return changed;
    }

    public static IReadOnlyList<string> For(Shift shift, CreateUpdateShiftDto dto)
    {
        var changed = new List<string>();
        if (shift.Type != dto.Type) changed.Add("ShiftType");
        if (!SameSegments(shift.Segments, dto.Segments)) changed.Add("Segments");
        if (shift.LateToleranceMinutes != dto.LateToleranceMinutes
            || shift.EarlyLeaveToleranceMinutes != dto.EarlyLeaveToleranceMinutes) changed.Add("Tolerance");
        if (shift.LunchStart != dto.LunchStart || shift.LunchEnd != dto.LunchEnd) changed.Add("Lunch");
        if (!shift.RestBreaks.Select(b => (b.Start, b.End)).SequenceEqual(dto.RestBreaks.Select(b => (b.Start, b.End)).OrderBy(b => b.Start))) changed.Add("RestBreaks");
        if (shift.OvertimeStartTime != dto.OvertimeStartTime) changed.Add("OvertimeStartTime");
        if (shift.PunchWindowStart != dto.PunchWindowStart || shift.PunchWindowEnd != dto.PunchWindowEnd) changed.Add("PunchWindow");
        if (shift.RequiredPunchCount != dto.RequiredPunchCount
            || shift.FlexInStart != dto.FlexInStart || shift.FlexInEnd != dto.FlexInEnd
            || shift.WorkDurationMinutes != dto.WorkDurationMinutes) changed.Add("Flexible");
        return changed;
    }

    private static bool SameWorkPattern(WorkPattern pattern, WorkPatternDto dto)
    {
        if (pattern.Type != dto.Type || pattern.ShiftId != dto.ShiftId
            || pattern.AnchorDate != dto.AnchorDate || pattern.RotationWeeks != dto.RotationWeeks) return false;
        if (!SameOrderedList(pattern.RestDays, dto.RestDays)) return false;
        if (!SameOrderedList(pattern.AltRestDays, dto.AltRestDays)) return false;
        if (!SameOrderedList(pattern.Sequence, dto.Sequence)) return false;
        return true;
    }

    private static bool SameShiftMatch(ShiftMatch? match, ShiftMatchDto? dto)
    {
        if (match == null || dto == null) return match == null && dto == null;
        // 输入还没过领域校验，可能缺候选或重复班次：比较不得先于校验崩掉，按「有变化」交给后面的校验去报
        if (dto.Candidates == null || match.Candidates.Count != dto.Candidates.Count) return false;
        var incoming = dto.Candidates.Select(c => (c.ShiftId, c.WindowStart, c.WindowEnd)).ToHashSet();
        return incoming.Count == match.Candidates.Count && match.Candidates.All(c => incoming.Contains((c.ShiftId, c.WindowStart, c.WindowEnd)));
    }

    private static bool SameOrderedList<T>(IReadOnlyList<T> left, IReadOnlyList<T> right)
    {
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
            if (!Equals(left[i], right[i])) return false;
        return true;
    }

    private static bool SameOvertimeRules(IReadOnlyList<OvertimeRule> rules, List<OvertimeRuleDto> dtoRules)
    {
        if (rules.Count != dtoRules.Count) return false;
        foreach (var rule in rules)
        {
            var match = dtoRules.FirstOrDefault(d => d.Category == rule.Category);
            if (match == null) return false;
            if (rule.Compensation != match.Compensation || rule.Multiplier != match.Multiplier
                || rule.RoundingMinutes != match.RoundingMinutes || rule.RoundingMode != match.RoundingMode || rule.DailyCapMinutes != match.DailyCapMinutes || rule.MinimumMinutes != match.MinimumMinutes || rule.RoundingToleranceMinutes != match.RoundingToleranceMinutes) return false;
        }
        return true;
    }

    private static bool SameSegments(IReadOnlyList<CheckInSegment> segments, List<CheckInSegmentDto> dtoSegments)
    {
        if (segments.Count != dtoSegments.Count) return false;
        var orderedDto = dtoSegments.OrderBy(s => s.Index).ToList();
        for (var i = 0; i < segments.Count; i++)
        {
            if (segments[i].Start != orderedDto[i].Start || segments[i].End != orderedDto[i].End) return false;
        }
        return true;
    }
}
