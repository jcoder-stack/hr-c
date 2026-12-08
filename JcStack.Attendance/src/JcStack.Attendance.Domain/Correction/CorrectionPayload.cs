using System;
using System.Collections.Generic;
using System.Text.Json;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Volo.Abp;

namespace JcStack.Attendance.Correction;

/// <summary>纠正记录的载荷：每种形式一个不可变记录，序列化成 JSON 存在聚合根上。</summary>
public abstract record CorrectionPayload;

/// <summary><paramref name="CountAsMakeup"/> 决定这次补卡是否计入补卡次数，不影响补出来的卡参与核算；旧载荷没有这个字段，按计入读。
/// <paramref name="Side"/> 是 HR 选的上 / 下班：按打卡匹配班次只认上班卡，不选的卡不参与匹配；旧载荷没有这个字段，按不选读。</summary>
public sealed record AddPunchPayload(DateTime PunchAtUtc, PunchKind Kind, bool CountAsMakeup = true, PunchType? Side = null) : CorrectionPayload;

/// <summary>同一张企微卡重新导入后 Id 会变，留着外部编号在重算时重新定位。</summary>
public sealed record VoidPunchPayload(Guid PunchId, string? ExternalRecordId, DateTime PunchAtUtc) : CorrectionPayload;

public sealed record AddRequestPayload(RequestKind Kind, LeaveType? LeaveType, RequestGranularity Granularity, DateOnly From, DateOnly To,
    DayPart? StartPart, DayPart? EndPart, DateTime? StartUtc, DateTime? EndUtc, decimal StatedDuration, DurationUnit Unit) : CorrectionPayload;

public sealed record ExcuseDayPayload(AttendanceIssueFlags ExcusedFlags) : CorrectionPayload;

/// <summary>HR 复核过的判定快照；重算后判定与快照不一致，确认即失效。</summary>
public sealed record ConfirmPayload(AttendanceIssueFlags Flags, int LateMinutes, int EarlyLeaveMinutes, int AbsentMinutes) : CorrectionPayload
{
    public static ConfirmPayload From(DayFigures f) => new(f.IssueFlags, f.LateMinutes, f.EarlyLeaveMinutes, f.AbsentMinutes);

    public bool Matches(DayFigures f) => Flags == f.IssueFlags && LateMinutes == f.LateMinutes && EarlyLeaveMinutes == f.EarlyLeaveMinutes && AbsentMinutes == f.AbsentMinutes;

    public static string Describe(AttendanceIssueFlags flags, int late, int early, int absent)
    {
        var parts = new List<string>();
        if (flags.HasFlag(AttendanceIssueFlags.Late)) parts.Add($"迟到 {late} 分钟");
        if (flags.HasFlag(AttendanceIssueFlags.EarlyLeave)) parts.Add($"早退 {early} 分钟");
        if (flags.HasFlag(AttendanceIssueFlags.MissingCheckIn)) parts.Add("缺上班卡");
        if (flags.HasFlag(AttendanceIssueFlags.MissingCheckOut)) parts.Add("缺下班卡");
        if (flags.HasFlag(AttendanceIssueFlags.Absent)) parts.Add($"旷工 {absent} 分钟");
        if (flags.HasFlag(AttendanceIssueFlags.ShiftMismatch)) parts.Add("班次与打卡不符");
        return parts.Count == 0 ? "无异常" : string.Join("、", parts);
    }
}

/// <summary>HR 确认当天排的这个班次是对的：核算不再判班次与打卡不符，按排班计入判罚。
/// 只认确认时的班次——之后改排成别的班次，这条确认不再适用，照常判。</summary>
public sealed record ConfirmSchedulePayload(Guid? ShiftId) : CorrectionPayload;

/// <summary>HR 选定一张请假以哪边时长为准。按企微审批编号定位单据（重新导入 Id 会变），记下选择时的企微时长：
/// 企微之后改了时长，这条选择不再适用，单据回到待确认。</summary>
public sealed record LeaveDurationPayload(string ExternalRecordId, LeaveDurationSide Side, decimal StatedDuration, DurationUnit StatedUnit) : CorrectionPayload
{
    public bool Matches(LeaveRequest l) => l.ExternalRecordId == ExternalRecordId && l.StatedDuration == StatedDuration && l.StatedUnit == StatedUnit;
}

/// <summary>一线人员对账里 HR 选了以文员表为准：当天结果按文员那一格算（见 <see cref="Calculation.ClerkDayOverride"/>）。记下那一格的原样与来自哪张表，文员表之后改了能看出来。
/// <paramref name="Overtime"/> 是文员这天加班行的小时数（空为 0）。<paramref name="WorkdayShiftId"/> 不为空时，系统这天本不是排班工作日，选择时一并给这天排上这个班。
/// <paramref name="AdoptOvertime"/> 为假表示选择时忽略了加班，只采用正班行与符号，加班照系统；<paramref name="OvertimeFedRegular"/> 记下选择时加班行是否参与了采用的正班。
/// <paramref name="KeepSystemLeaveType"/> 为真表示选择时忽略了假别：系统当天有请假时假别照系统、只把时长调成文员的，没有时才用文员写的假别。</summary>
public sealed record ClerkDayPayload(decimal? Hours, ClerkMarks Marks, string Text, string Source, decimal Overtime = 0, Guid? WorkdayShiftId = null, bool AdoptOvertime = true, bool OvertimeFedRegular = false,
    bool KeepSystemLeaveType = false) : CorrectionPayload
{
    /// <summary>没采用加班的选择，加班行改了不算失效；加班行参与了采用的正班时仍要对得上。
    /// 只能按系统假别记的选择（假别照系统的司龄假），系统当天不再有请假时就套用不了，也算失效。</summary>
    /// <param name="systemHasLeave">系统当天（以文员为准之前的原算值）有请假。</param>
    public bool Matches(decimal? hours, ClerkMarks marks, decimal overtime, bool systemHasLeave = true)
        => CorrectionPayloads.SameClerkCell(Hours, Marks, AdoptOvertime || OvertimeFedRegular ? Overtime : overtime, hours, marks, overtime)
           && (systemHasLeave || !new Calculation.ClerkDayOverride(Hours, Marks, Overtime, Guid.Empty, KeepSystemLeaveType: KeepSystemLeaveType).NeedsSystemLeave);
}

/// <summary>一线人员对账里 HR 选了以系统为准：不改任何数字，只记当时文员那一格，下次对账认得出这天已核对过。</summary>
public sealed record KeepSystemPayload(decimal? Hours, ClerkMarks Marks, string Text, string Source, decimal Overtime = 0) : CorrectionPayload
{
    public bool Matches(decimal? hours, ClerkMarks marks, decimal overtime) => CorrectionPayloads.SameClerkCell(Hours, Marks, Overtime, hours, marks, overtime);
}

public static class CorrectionPayloads
{
    /// <summary>一线人员对账的选择还对得上文员表这一格：正班行、符号、加班行都没改。</summary>
    public static bool SameClerkCell(decimal? hours, ClerkMarks marks, decimal overtime, decimal? nowHours, ClerkMarks nowMarks, decimal nowOvertime)
        => hours == nowHours && marks == nowMarks && overtime == nowOvertime;

    public static CorrectionKind KindOf(CorrectionPayload payload) => payload switch
    {
        AddPunchPayload => CorrectionKind.AddPunch,
        VoidPunchPayload => CorrectionKind.VoidPunch,
        AddRequestPayload => CorrectionKind.AddRequest,
        ExcuseDayPayload => CorrectionKind.ExcuseDay,
        ConfirmPayload => CorrectionKind.Confirm,
        ConfirmSchedulePayload => CorrectionKind.ConfirmSchedule,
        LeaveDurationPayload => CorrectionKind.LeaveDuration,
        ClerkDayPayload => CorrectionKind.ClerkDay,
        KeepSystemPayload => CorrectionKind.KeepSystem,
        _ => throw new ArgumentOutOfRangeException(nameof(payload), payload.GetType().Name)
    };

    public static string Serialize(CorrectionPayload payload)
        => JsonSerializer.Serialize(payload, payload.GetType(), (JsonSerializerOptions?)null);

    public static CorrectionPayload Deserialize(CorrectionKind kind, string json)
    {
        var payload = kind switch
        {
            CorrectionKind.AddPunch => (CorrectionPayload?)JsonSerializer.Deserialize<AddPunchPayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.VoidPunch => JsonSerializer.Deserialize<VoidPunchPayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.AddRequest => JsonSerializer.Deserialize<AddRequestPayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.ExcuseDay => JsonSerializer.Deserialize<ExcuseDayPayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.Confirm => JsonSerializer.Deserialize<ConfirmPayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.ConfirmSchedule => JsonSerializer.Deserialize<ConfirmSchedulePayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.LeaveDuration => JsonSerializer.Deserialize<LeaveDurationPayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.ClerkDay => JsonSerializer.Deserialize<ClerkDayPayload>(json, (JsonSerializerOptions?)null),
            CorrectionKind.KeepSystem => JsonSerializer.Deserialize<KeepSystemPayload>(json, (JsonSerializerOptions?)null),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return Check.NotNull(payload, nameof(payload));
    }
}
