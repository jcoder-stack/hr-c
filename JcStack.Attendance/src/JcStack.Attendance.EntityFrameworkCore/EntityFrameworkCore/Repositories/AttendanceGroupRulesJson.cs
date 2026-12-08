using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace JcStack.Attendance.Policy;

/// <summary>考勤组版本快照的 JSON 列格式。值对象没有可供反序列化的构造函数，读回时经各自的工厂方法重建；
/// 枚举存名称，中文不转义。</summary>
internal static class AttendanceGroupRulesJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(AttendanceGroupRules rules) => JsonSerializer.Serialize(ToDoc(rules), Options);

    public static AttendanceGroupRules Deserialize(string json) => FromDoc(JsonSerializer.Deserialize<RulesDoc>(json, Options)!);

    private sealed record RulesDoc(
        string Name, PatternDoc WorkPattern, string? HolidayCalendarCode, List<ShiftMatchCandidate>? ShiftMatch,
        bool OvertimeEnabled, List<OvertimeDoc> OvertimeRules, int? MonthlyOvertimeCapMinutes, int? MakeupDeadlineHours,
        bool GenerateIssues, SettlementMode SettlementMode,
        int? LateAbsenceGraceMinutes, int? LateAbsenceStepMinutes, int? EarlyLeaveAbsenceGraceMinutes, int? EarlyLeaveAbsenceStepMinutes);

    private sealed record PatternDoc(
        WorkPatternType Type, Guid? ShiftId, List<DayOfWeek> RestDays, List<DayOfWeek> AltRestDays, List<Guid?> Sequence,
        DateOnly? AnchorDate, int? RotationWeeks);

    private sealed record OvertimeDoc(
        DayKindCategory Category, OvertimeCompensation Compensation, decimal Multiplier, int RoundingMinutes, RoundingMode? RoundingMode, int? DailyCapMinutes, int? MinimumMinutes = null, int? RoundingToleranceMinutes = null);

    private static RulesDoc ToDoc(AttendanceGroupRules r) => new(
        r.Name,
        new PatternDoc(r.WorkPattern.Type, r.WorkPattern.ShiftId, r.WorkPattern.RestDays.ToList(), r.WorkPattern.AltRestDays.ToList(),
            r.WorkPattern.Sequence.ToList(), r.WorkPattern.AnchorDate, r.WorkPattern.RotationWeeks),
        r.HolidayCalendarCode,
        r.ShiftMatch?.Candidates.ToList(),
        r.OvertimeEnabled,
        r.OvertimeRules.Select(o => new OvertimeDoc(o.Category, o.Compensation, o.Multiplier, o.RoundingMinutes, o.RoundingMode, o.DailyCapMinutes, o.MinimumMinutes, o.RoundingToleranceMinutes)).ToList(),
        r.MonthlyOvertimeCapMinutes, r.MakeupDeadlineHours, r.GenerateIssues, r.SettlementMode,
        r.LateAbsenceGraceMinutes, r.LateAbsenceStepMinutes, r.EarlyLeaveAbsenceGraceMinutes, r.EarlyLeaveAbsenceStepMinutes);

    private static AttendanceGroupRules FromDoc(RulesDoc d) => new(
        d.Name,
        ToPattern(d.WorkPattern),
        d.HolidayCalendarCode,
        d.ShiftMatch == null ? null : Policy.ShiftMatch.Create(d.ShiftMatch),
        d.OvertimeEnabled,
        d.OvertimeRules.Select(o => new OvertimeRule(o.Category, o.Compensation, o.Multiplier, o.RoundingMinutes, o.RoundingMode, o.DailyCapMinutes, o.MinimumMinutes, o.RoundingToleranceMinutes)).ToArray(),
        d.MonthlyOvertimeCapMinutes, d.MakeupDeadlineHours, d.GenerateIssues, d.SettlementMode,
        d.LateAbsenceGraceMinutes, d.LateAbsenceStepMinutes, d.EarlyLeaveAbsenceGraceMinutes, d.EarlyLeaveAbsenceStepMinutes);

    private static WorkPattern ToPattern(PatternDoc p) => p.Type switch
    {
        WorkPatternType.Weekly => Policy.WorkPattern.Weekly(p.ShiftId!.Value, p.RestDays),
        WorkPatternType.AlternatingWeekly => Policy.WorkPattern.AlternatingWeekly(p.ShiftId!.Value, p.RestDays, p.AltRestDays, p.AnchorDate!.Value),
        WorkPatternType.Cycle => Policy.WorkPattern.Cycle(p.Sequence, p.AnchorDate!.Value),
        WorkPatternType.Rotation => Policy.WorkPattern.Rotation(p.Sequence.Select(x => x!.Value).ToList(), p.RestDays, p.RotationWeeks!.Value, p.AnchorDate!.Value),
        _ => throw new NotSupportedException($"Unknown work pattern type {p.Type}.")
    };
}
