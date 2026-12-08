using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Policy;

/// <summary>考勤组某一版的规则快照：随版本变化的字段全在这里，编码、启用状态留在组上。</summary>
public sealed record AttendanceGroupRules(
    string Name,
    WorkPattern WorkPattern,
    string? HolidayCalendarCode,
    ShiftMatch? ShiftMatch,
    bool OvertimeEnabled,
    IReadOnlyList<OvertimeRule> OvertimeRules,
    int? MonthlyOvertimeCapMinutes,
    int? MakeupDeadlineHours,
    bool GenerateIssues,
    SettlementMode SettlementMode,
    int? LateAbsenceGraceMinutes,
    int? LateAbsenceStepMinutes,
    int? EarlyLeaveAbsenceGraceMinutes,
    int? EarlyLeaveAbsenceStepMinutes)
{
    // 记录默认按引用比较列表，OvertimeRule 也只提供 ValueEquals；不改写的话两份内容相同的快照会被判为不同版本
    public bool Equals(AttendanceGroupRules? other)
        => other is not null
           && Name == other.Name && WorkPattern.Equals(other.WorkPattern) && HolidayCalendarCode == other.HolidayCalendarCode
           && Equals(ShiftMatch, other.ShiftMatch) && OvertimeEnabled == other.OvertimeEnabled
           && OvertimeRules.Count == other.OvertimeRules.Count && OvertimeRules.Zip(other.OvertimeRules).All(p => p.First.ValueEquals(p.Second))
           && MonthlyOvertimeCapMinutes == other.MonthlyOvertimeCapMinutes && MakeupDeadlineHours == other.MakeupDeadlineHours
           && GenerateIssues == other.GenerateIssues && SettlementMode == other.SettlementMode
           && LateAbsenceGraceMinutes == other.LateAbsenceGraceMinutes && LateAbsenceStepMinutes == other.LateAbsenceStepMinutes
           && EarlyLeaveAbsenceGraceMinutes == other.EarlyLeaveAbsenceGraceMinutes && EarlyLeaveAbsenceStepMinutes == other.EarlyLeaveAbsenceStepMinutes;

    /// <summary>两版生成的排班是否相同：排班只取模式、班次匹配与节假日日历，其余规则只影响核算。</summary>
    public bool SameSchedule(AttendanceGroupRules other)
        => WorkPattern.Equals(other.WorkPattern) && Equals(ShiftMatch, other.ShiftMatch) && HolidayCalendarCode == other.HolidayCalendarCode;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name); hash.Add(WorkPattern); hash.Add(HolidayCalendarCode); hash.Add(ShiftMatch); hash.Add(OvertimeEnabled);
        foreach (var rule in OvertimeRules) { hash.Add(rule.Category); hash.Add(rule.Multiplier); hash.Add(rule.RoundingMinutes); }
        hash.Add(MonthlyOvertimeCapMinutes); hash.Add(MakeupDeadlineHours); hash.Add(GenerateIssues); hash.Add(SettlementMode);
        hash.Add(LateAbsenceGraceMinutes); hash.Add(LateAbsenceStepMinutes); hash.Add(EarlyLeaveAbsenceGraceMinutes); hash.Add(EarlyLeaveAbsenceStepMinutes);
        return hash.ToHashCode();
    }
}
