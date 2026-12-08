using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace JcStack.Attendance.Policy;

/// <summary>班次版本快照的 JSON 列格式。班段没有可供反序列化的构造函数，读回时重建；枚举存名称，中文不转义。</summary>
internal static class ShiftRulesJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SerializeBreaks(IReadOnlyList<ShiftRestBreak> breaks) => JsonSerializer.Serialize(breaks, Options);

    public static IReadOnlyList<ShiftRestBreak> DeserializeBreaks(string json)
        => string.IsNullOrEmpty(json) ? Array.Empty<ShiftRestBreak>() : JsonSerializer.Deserialize<ShiftRestBreak[]>(json, Options)!;

    public static string Serialize(ShiftRules rules) => JsonSerializer.Serialize(ToDoc(rules), Options);

    public static ShiftRules Deserialize(string json) => FromDoc(JsonSerializer.Deserialize<RulesDoc>(json, Options)!);

    private sealed record SegmentDoc(int Index, TimeSpan Start, TimeSpan End);

    private sealed record RulesDoc(
        string Name, ShiftType Type, List<SegmentDoc> Segments, int LateToleranceMinutes, int EarlyLeaveToleranceMinutes,
        int? RequiredPunchCount, TimeSpan? FlexInStart, TimeSpan? FlexInEnd, int? WorkDurationMinutes,
        TimeSpan? LunchStart, TimeSpan? LunchEnd, TimeSpan? OvertimeStartTime, TimeSpan? PunchWindowStart, TimeSpan? PunchWindowEnd,
        IReadOnlyList<ShiftRestBreak>? RestBreaks = null);

    private static RulesDoc ToDoc(ShiftRules r) => new(
        r.Name, r.Type, r.Segments.Select(s => new SegmentDoc(s.Index, s.Start, s.End)).ToList(),
        r.LateToleranceMinutes, r.EarlyLeaveToleranceMinutes, r.RequiredPunchCount, r.FlexInStart, r.FlexInEnd, r.WorkDurationMinutes,
        r.LunchStart, r.LunchEnd, r.OvertimeStartTime, r.PunchWindowStart, r.PunchWindowEnd, r.RestBreaks);

    private static ShiftRules FromDoc(RulesDoc d) => new(
        d.Name, d.Type, d.Segments.Select(s => new CheckInSegment(s.Index, s.Start, s.End)).ToArray(),
        d.LateToleranceMinutes, d.EarlyLeaveToleranceMinutes, d.RequiredPunchCount, d.FlexInStart, d.FlexInEnd, d.WorkDurationMinutes,
        d.LunchStart, d.LunchEnd, d.OvertimeStartTime, d.PunchWindowStart, d.PunchWindowEnd)
        { RestBreaks = d.RestBreaks ?? Array.Empty<ShiftRestBreak>() };
}
