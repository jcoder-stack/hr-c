using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JcStack.Attendance.Import;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

public sealed record WeComApprovalRows(
    ApprovalParseResult<LeaveRow> Leaves, ApprovalParseResult<OutingRow> Outings,
    ApprovalParseResult<BusinessTripRow> Trips, ApprovalParseResult<MakeupRow> Makeups,
    IReadOnlyList<SyncRunItemDraft> Unrecognized)
{
    /// <summary>
    /// 只留日子与 <paramref name="from"/>～<paramref name="to"/> 有交集的单：<paramref name="from"/> 之前的日子归 Excel 导入管，接口不碰；
    /// 手动补拉一段日子时，范围之外的单也不碰。<paramref name="to"/> 为 null 表示不限。
    /// </summary>
    public WeComApprovalRows Within(DateOnly from, DateOnly? to) => this with
    {
        Leaves = Keep(Leaves, from, to), Outings = Keep(Outings, from, to), Trips = Keep(Trips, from, to), Makeups = Keep(Makeups, from, to)
    };

    private static ApprovalParseResult<T> Keep<T>(ApprovalParseResult<T> parsed, DateOnly from, DateOnly? to) where T : IApprovalRow
        => new(parsed.Rows.Where(r => ApprovalRowRange.Of(r) is var range && range.To >= from && (to is null || range.From <= to)).ToList(), parsed.Errors);
}

/// <summary>把企微接口数据映射成与 Excel 解析同形的导入行，让接口同步与文件导入共用同一条落库管线。</summary>
public static class WeComRowMapper
{
    private const string UnpunchedMark = "未打卡";
    private static readonly TimeSpan Noon = TimeSpan.FromHours(12);

    public static PunchParseResult MapPunches(IReadOnlyList<WeComPunch> punches, IReadOnlyList<WeComDayRule> dayRules,
        IReadOnlyDictionary<string, string> namesByUserId, TimeZoneInfo tz)
    {
        var rows = new List<PunchRow>(punches.Count);
        var rowNo = 0;
        foreach (var p in punches)
        {
            var local = LocalMinute(p.CheckinTimeUtc, tz);
            // 未打卡行的时刻填的是排班时刻，只能凭「未打卡」标记认：审批通过的补卡、管理员补的卡时刻也正好等于排班时刻，却是真实的卡
            var missed = p.ExceptionType.Contains(UnpunchedMark);
            TimeSpan? time = missed ? null : local.TimeOfDay;
            rows.Add(new PunchRow(++rowNo, p.UserId, NameOf(namesByUserId, p.UserId), null, p.GroupName, PunchTypeText(p.CheckinType),
                DateOnly.FromDateTime(local), time, false, string.IsNullOrEmpty(p.ExceptionType) ? "正常" : p.ExceptionType, null, true));
        }

        var snapshots = dayRules
            .Select(r => new PunchSnapshotRow(r.UserId, LocalTime.ToLocalDate(r.DateUtc, tz), r.GroupName, ShiftText(r.Segments), r.GroupId))
            .ToList();
        return new PunchParseResult(rows, Array.Empty<ImportRowError>(), snapshots, null);
    }

    public static WeComApprovalRows MapApprovals(IReadOnlyList<(int RecordType, WeComApproval Approval)> items,
        IReadOnlyDictionary<string, string> namesByUserId, TimeZoneInfo tz, ApprovalFieldMap fields)
    {
        string NameOrAccount(string userId) => namesByUserId.TryGetValue(userId, out var n) ? n : userId;
        var leaves = new List<LeaveRow>();
        var outings = new List<OutingRow>();
        var trips = new List<BusinessTripRow>();
        var makeups = new List<MakeupRow>();
        var unrecognized = new List<SyncRunItemDraft>();

        for (var i = 0; i < items.Count; i++)
        {
            var (recordType, a) = items[i];
            if (!TryStatus(a.Status, out var status))
            {
                unrecognized.Add(Unknown(a, $"审批状态无法识别：{a.Status}"));
                continue;
            }
            var controls = a.Extras?.Controls ?? [];
            var reasonIds = recordType switch
            {
                1 => fields.LeaveReason, 2 => fields.MakeupReason, 3 => fields.TripReason, 4 => fields.OutingReason, _ => []
            };
            var head = new ApprovalHead(i + 1, a.SpNo, a.ApplicantUserId, NameOf(namesByUserId, a.ApplicantUserId), status,
                LocalTime.ToLocal(a.ApplyTimeUtc, tz), a.CompletedAtUtc.HasValue ? LocalTime.ToLocal(a.CompletedAtUtc.Value, tz) : null,
                ApprovalTextBuilder.FieldValue(controls, reasonIds), ApprovalTextBuilder.Remark(a, NameOrAccount, tz),
                ApprovalTextBuilder.ApprovalComment(a, NameOrAccount, tz), true);

            var error = recordType switch
            {
                1 => MapLeave(head, a, tz, leaves, ApprovalTextBuilder.FieldValue(controls, fields.LeaveCategory)),
                2 => MapMakeup(head, a, tz, makeups),
                3 => MapTrip(head, a, tz, trips, ApprovalTextBuilder.FieldValue(controls, fields.TripDestination)),
                4 => MapOuting(head, a, tz, outings, ApprovalTextBuilder.FieldValue(controls, fields.OutingLocation)),
                _ => $"审批类型无法识别：{recordType}"
            };
            if (error != null) unrecognized.Add(Unknown(a, error));
        }

        var none = Array.Empty<ImportRowError>();
        return new WeComApprovalRows(new(leaves, none), new(outings, none), new(trips, none), new(makeups, none), unrecognized);
    }

    /// <summary>「08:00-12:00、13:30-17:30」；≥ 86400 秒写「次日HH:mm」；没有段写「休息」。</summary>
    public static string ShiftText(IReadOnlyList<WeComShiftSegment> segments)
        => segments.Count == 0
            ? "休息"
            : string.Join("、", segments.Select(s => $"{Clock(s.WorkSec)}-{Clock(s.OffWorkSec)}"));

    private static string Clock(int sec)
    {
        var next = sec >= 86400;
        var t = TimeSpan.FromSeconds(next ? sec - 86400 : sec);
        return $"{(next ? "次日" : "")}{(int)t.TotalHours:00}:{t.Minutes:00}";
    }

    private static string PunchTypeText(string checkinType) => checkinType switch
    {
        "上班打卡" => "上班",
        "下班打卡" => "下班",
        _ => checkinType
    };

    private static string? MapLeave(ApprovalHead head, WeComApproval a, TimeZoneInfo tz, List<LeaveRow> rows, string? category)
    {
        if (a.Vacation is not { } v) return "缺少请假控件";
        var range = v.Range;
        var begin = LocalMinute(range.BeginUtc, tz);
        var end = LocalMinute(range.EndUtc, tz);
        switch (range.Type)
        {
            case "hour":
                if (end <= begin) return "结束时间不晚于开始时间";
                rows.Add(new LeaveRow(head, category, v.TypeName, RequestGranularity.Hourly, DateOnly.FromDateTime(begin), DateOnly.FromDateTime(end),
                    null, null, begin, end, StatedText(range, DurationUnit.Hours), Stated(range, DurationUnit.Hours), DurationUnit.Hours));
                return null;
            case "halfday":
                var (sd, sp, ed, ep) = HalfDaySpan(begin, end, halfDayCoded: true);
                if (ed < sd || (ed == sd && ep < sp)) return "结束早于开始";
                rows.Add(new LeaveRow(head, category, v.TypeName, RequestGranularity.HalfDay, sd, ed, sp, ep, null, null,
                    StatedText(range, DurationUnit.Days), Stated(range, DurationUnit.Days), DurationUnit.Days));
                return null;
            default:
                return $"请假时段类型无法识别：{range.Type}";
        }
    }

    private static string? MapOuting(ApprovalHead head, WeComApproval a, TimeZoneInfo tz, List<OutingRow> rows, string? location)
    {
        if (a.Attendance is not { } c) return "缺少外出控件";
        if (c.Range.Type != "hour") return $"外出时段类型无法识别：{c.Range.Type}";
        var begin = LocalMinute(c.Range.BeginUtc, tz);
        var end = LocalMinute(c.Range.EndUtc, tz);
        if (end <= begin) return "结束时间不晚于开始时间";
        rows.Add(new OutingRow(head, begin, end, location, StatedText(c.Range, DurationUnit.Hours), Stated(c.Range, DurationUnit.Hours), DurationUnit.Hours));
        return null;
    }

    private static string? MapTrip(ApprovalHead head, WeComApproval a, TimeZoneInfo tz, List<BusinessTripRow> rows, string? destination)
    {
        if (a.Attendance is not { } c) return "缺少出差控件";
        var range = c.Range;
        if (range.Type is not ("halfday" or "hour")) return $"出差时段类型无法识别：{range.Type}";
        var begin = LocalMinute(range.BeginUtc, tz);
        var end = LocalMinute(range.EndUtc, tz);
        var (sd, sp, ed, ep) = HalfDaySpan(begin, end, halfDayCoded: range.Type == "halfday");
        if (ed < sd || (ed == sd && ep < sp)) return "结束早于开始";
        var unit = range.Type == "hour" ? DurationUnit.Hours : DurationUnit.Days;
        rows.Add(new BusinessTripRow(head, sd, sp, ed, ep, destination, StatedText(range, unit), Stated(range, unit), unit));
        return null;
    }

    private static string? MapMakeup(ApprovalHead head, WeComApproval a, TimeZoneInfo tz, List<MakeupRow> rows)
    {
        if (a.PunchCorrection is not { } m) return "缺少补卡控件";
        var punch = LocalMinute(m.TimeUtc, tz);
        var slot = string.IsNullOrWhiteSpace(m.State) ? null : m.State.Trim();
        var day = m.DayUtc is { } d ? DateOnly.FromDateTime(LocalTime.ToLocal(d, tz)) : DateOnly.FromDateTime(punch);
        rows.Add(new MakeupRow(head, day, WeComPunchStatus.MakeupSideOf(slot), slot, punch));
        return null;
    }

    /// <summary>
    /// 开始 12:00 前算上午。<paramref name="halfDayCoded"/>（halfday 类型）时结束也是最后那个半天的起点：00:00 上午、12:00 下午；
    /// 否则结束是真实时刻：恰为 00:00 表示前一天下午结束，12:00 及之前算当天上午。
    /// </summary>
    private static (DateOnly StartDate, DayPart StartPart, DateOnly EndDate, DayPart EndPart) HalfDaySpan(DateTime begin, DateTime end, bool halfDayCoded)
    {
        var startPart = begin.TimeOfDay < Noon ? DayPart.Morning : DayPart.Afternoon;
        var endDate = DateOnly.FromDateTime(end);
        DayPart endPart;
        if (halfDayCoded) endPart = end.TimeOfDay < Noon ? DayPart.Morning : DayPart.Afternoon;
        else if (end.TimeOfDay == TimeSpan.Zero) { endDate = endDate.AddDays(-1); endPart = DayPart.Afternoon; }
        else endPart = end.TimeOfDay <= Noon ? DayPart.Morning : DayPart.Afternoon;
        return (DateOnly.FromDateTime(begin), startPart, endDate, endPart);
    }

    private static decimal Stated(WeComDateRange range, DurationUnit unit)
        => Math.Round(range.DurationSec / (unit == DurationUnit.Days ? 86400m : 3600m), 2);

    private static string StatedText(WeComDateRange range, DurationUnit unit)
        => Stated(range, unit).ToString("0.##", CultureInfo.InvariantCulture) + (unit == DurationUnit.Days ? "天" : "小时");

    private static bool TryStatus(int code, out WeComApprovalStatus status)
    {
        switch (code)
        {
            case 1: status = WeComApprovalStatus.Pending; return true;
            case 2: status = WeComApprovalStatus.Approved; return true;
            case 3: status = WeComApprovalStatus.Rejected; return true;
            case 4: status = WeComApprovalStatus.Revoked; return true;
            case 6: status = WeComApprovalStatus.RevokedAfterApproval; return true;
            case 7: status = WeComApprovalStatus.Revoked; return true;
            default: status = default; return false;
        }
    }

    private static SyncRunItemDraft Unknown(WeComApproval a, string reason)
        => new(SyncRunItemType.UnrecognizedApproval, null, null, a.ApplicantUserId, $"审批单 {a.SpNo}：{reason}", ExternalKey: a.SpNo);

    /// <summary>Excel 的时刻只到分钟，入库去重按分钟比较，接口的秒要截掉才认得出同一分钟。</summary>
    private static DateTime LocalMinute(DateTime utc, TimeZoneInfo tz)
    {
        var local = LocalTime.ToLocal(utc, tz);
        return new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, local.Kind);
    }

    private static string NameOf(IReadOnlyDictionary<string, string> names, string userId)
        => names.TryGetValue(userId, out var n) ? n : "";
}
