using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Punch;

/// <summary>个人日历【企微打卡记录】页签里的人员信息；缺失的项留空。</summary>
public sealed record WeComLivePerson(string Name, string Account, string? Department, string? Title, string? EmployeeNo);

/// <summary>
/// 把企微日报与打卡明细摆成与导出文件同名同序的两张表；接口没有的值留空，不推算。
/// 传入 range 时，范围外的日报只用于判断打卡归属，不出现在两张表里。
/// </summary>
public static class WeComLiveRecordsAssembler
{
    private const int SecondsPerDay = 86400;
    private const string Dash = "--";
    private const string RestText = "休息";
    private const string UnpunchedMark = "未打卡";
    private const string TimeException = "时间异常";
    private static readonly string[] WeekdayNames = { "日", "一", "二", "三", "四", "五", "六" };

    private static readonly (int Code, string Label, string Unit)[] ExceptionKinds =
    {
        (1, "迟到", "分钟"), (2, "早退", "分钟"), (4, "旷工", "分钟"), (3, "缺卡", ""), (5, "地点异常", ""), (6, "设备异常", ""),
    };

    public static (WeComRawTable Summary, WeComRawTable Detail) Build(
        WeComLivePerson person,
        IReadOnlyList<WeComDayReport> reports,
        IReadOnlyList<WeComPunchDetail> punches,
        IReadOnlyDictionary<DateOnly, string> requestText,
        TimeZoneInfo zone,
        (DateOnly From, DateOnly To)? range = null)
    {
        var attributed = Attribute(punches, reports, zone);
        if (range is { } r)
        {
            attributed = attributed.Where(x => x.Day >= r.From && x.Day <= r.To).ToList();
            reports = reports.Where(x => LocalDate(x, zone) >= r.From && LocalDate(x, zone) <= r.To).ToList();
        }
        var normalized = NormalizeRequestText(requestText, reports, zone);
        return (BuildSummary(person, reports, attributed, normalized, zone), BuildDetail(person, reports, attributed, normalized, zone));
    }

    /// <summary>一张打卡落到哪一天：<paramref name="Scheduled"/> 为应打卡时刻（当地），<paramref name="Missed"/> 表示接口标了未打卡。</summary>
    private sealed record AttributedPunch(WeComPunchDetail Punch, DateTime Actual, DateTime? Scheduled, DateOnly Day, bool Missed);

    private static List<AttributedPunch> Attribute(IReadOnlyList<WeComPunchDetail> punches, IReadOnlyList<WeComDayReport> reports, TimeZoneInfo zone)
        => punches
            .Select(p =>
            {
                var actual = TimeZoneInfo.ConvertTimeFromUtc(p.CheckinTimeUtc, zone);
                var scheduled = p.ScheduledUtc is { } s ? TimeZoneInfo.ConvertTimeFromUtc(s, zone) : (DateTime?)null;
                return new AttributedPunch(p, actual, scheduled, AttributedDay(actual, scheduled, reports, zone), p.ExceptionType.Contains(UnpunchedMark));
            })
            .OrderBy(x => x.Day).ThenBy(x => x.Actual)
            .ToList();

    private static DateOnly LocalDate(WeComDayReport r, TimeZoneInfo zone)
        => LocalTime.ToLocalDate(r.Date, zone);

    private const int OutingType = 4;
    private const int TripType = 3;
    private const int MakeupType = 2;
    private static readonly int[] NonLeaveTypes = { MakeupType, TripType, OutingType, 5, 100 };

    private static bool Happened(WeComDayReportSpItem i) => i.Duration > 0 || i.Count > 0;

    private static bool HasLeave(WeComDayReport r) => r.SpItems.Any(i => Happened(i) && !NonLeaveTypes.Contains(i.Type));

    private static bool HasKind(WeComDayReport r, int type) => r.SpItems.Any(i => Happened(i) && i.Type == type);

    /// <summary>企微有些休息日的 day_type 仍是工作日，只是没有班段。</summary>
    private static bool IsRestDay(WeComDayReport r) => r.DayType != 0 || r.Segments.Count == 0;

    /// <summary>休息日且没有打卡、异常、假勤项时才写「休息」，否则企微写「--」。</summary>
    private static bool PureRestDay(WeComDayReport r, bool hasClock)
        => IsRestDay(r) && r.CheckinCount == 0 && !hasClock
           && r.Exceptions.All(e => e.Count == 0) && !r.SpItems.Any(Happened);

    /// <summary>系统里的假期类型名可能是合并名（如「事假、年假」），文件写的是当天实际的假期。</summary>
    private static IReadOnlyDictionary<DateOnly, string> NormalizeRequestText(
        IReadOnlyDictionary<DateOnly, string> requestText, IReadOnlyList<WeComDayReport> reports, TimeZoneInfo zone)
    {
        var leaveNames = reports.GroupBy(r => LocalDate(r, zone)).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<string>)g.SelectMany(r => r.SpItems)
                .Where(i => Happened(i) && !NonLeaveTypes.Contains(i.Type)).Select(i => i.Name).Distinct().ToList());
        return requestText.ToDictionary(p => p.Key,
            p => WeComLiveRequestText.ResolveMergedNames(p.Value, leaveNames.GetValueOrDefault(p.Key, Array.Empty<string>())));
    }

    private static WeComRawTable BuildSummary(
        WeComLivePerson person, IReadOnlyList<WeComDayReport> reports, IReadOnlyList<AttributedPunch> attributed,
        IReadOnlyDictionary<DateOnly, string> requestText, TimeZoneInfo zone)
    {
        var ordered = reports.OrderBy(r => r.Date).ToList();
        var clockByDay = attributed.Where(x => !x.Missed).GroupBy(x => x.Day)
            .ToDictionary(g => g.Key, g => string.Join(" ", g.Select(RecordText)));
        var spColumns = SpColumns(ordered);

        var columns = new List<WeComRawColumn>
        {
            new(null, "时间"), new(null, "姓名"), new(null, "账号"),
            new("基础信息", "部门"), new("基础信息", "职务"), new("基础信息", "工号"),
            new("考勤概况", "所属规则"), new("考勤概况", "班次"), new("考勤概况", "最早"), new("考勤概况", "最晚"),
            new("考勤概况", "打卡次数(次)"), new("考勤概况", "标准工作时长(小时)"), new("考勤概况", "实际工作时长(小时)"),
            new("考勤概况", "假勤申请"), new("考勤概况", "考勤结果"),
            new("异常统计", "异常合计(次)"),
            new("异常统计", "迟到次数(次)"), new("异常统计", "迟到时长(分钟)"),
            new("异常统计", "早退次数(次)"), new("异常统计", "早退时长(分钟)"),
            new("异常统计", "旷工次数(次)"), new("异常统计", "旷工时长(分钟)"),
            new("异常统计", "缺卡次数(次)"), new("异常统计", "地点异常(次)"), new("异常统计", "设备异常(次)"),
            new("加班统计", "加班时长(小时)"),
        };
        columns.AddRange(spColumns.Select(c => new WeComRawColumn("假勤统计", c.Header)));
        columns.Add(new WeComRawColumn(null, "打卡时间记录"));

        var rows = ordered.Select(r => new WeComRawTableRow(LocalDate(r, zone), columns.Select(c => CellFor(c, person, r, spColumns, requestText, clockByDay, zone)).ToList())).ToList();
        return new WeComRawTable(columns, rows);
    }

    /// <summary>接口没有校准标记，校准卡都写了备注，所以把备注原文放在时间后面，由 HR 判断，不从文字推断。</summary>
    private static string RecordText(AttributedPunch x)
    {
        var clock = ClockText(x.Actual, x.Day);
        return string.IsNullOrWhiteSpace(x.Punch.Notes) ? clock : $"{clock}({x.Punch.Notes.Trim()})";
    }

    private static WeComRawCell? CellFor(
        WeComRawColumn col, WeComLivePerson person, WeComDayReport r,
        IReadOnlyList<SpColumn> spColumns, IReadOnlyDictionary<DateOnly, string> requestText,
        IReadOnlyDictionary<DateOnly, string> clockByDay, TimeZoneInfo zone)
    {
        var date = LocalDate(r, zone);
        WeComRawCell Make(string? value, WeComCellTone? tone = null) => new(col.Group, col.Name, value, tone);

        int Count(int code) => r.Exceptions.Where(e => e.Exception == code).Sum(e => e.Count);
        int Seconds(int code) => r.Exceptions.Where(e => e.Exception == code).Sum(e => e.Duration);
        WeComCellTone? Flag(int code) => Count(code) > 0 ? WeComCellTone.Danger : null;
        var total = ExceptionKinds.Sum(k => Count(k.Code));

        if (col.Group == "假勤统计")
        {
            var sp = spColumns.First(c => c.Header == col.Name);
            var items = r.SpItems.Where(i => i.Name == sp.Name).ToList();
            return Make(sp.Unit switch
            {
                SpUnit.Hours => Number(items.Sum(i => i.Duration) / 3600d),
                SpUnit.Days => Number(items.Sum(i => i.Duration) / (double)SecondsPerDay),
                _ => Number(items.Sum(i => i.Count)),
            });
        }

        foreach (var (code, label, unit) in ExceptionKinds)
        {
            if (col.Group != "异常统计") break;
            if (col.Name == label + "次数(次)" || col.Name == label + "(次)")
                return Make(Number(Count(code)), Flag(code));
            if (unit == "分钟" && col.Name == label + "时长(分钟)")
                return Make(Number(Math.Round(Seconds(code) / 60d, MidpointRounding.AwayFromZero)), Flag(code));
        }

        return col.Name switch
        {
            "时间" => Make(DateText(date)),
            "姓名" => Make(person.Name),
            "账号" => Make(person.Account),
            "部门" => Make(person.Department),
            "职务" => Make(person.Title),
            "工号" => Make(OrDash(person.EmployeeNo)),
            "所属规则" => Make(r.GroupName),
            "班次" => !IsRestDay(r) ? Make(WeComRowMapper.ShiftText(r.Segments))
                : PureRestDay(r, clockByDay.ContainsKey(date)) ? Make(RestText, WeComCellTone.Muted) : Make(Dash),
            "最早" => Make(r.EarliestTime is { } e ? ClockText(e) : NoPunchText(r)),
            "最晚" => Make(r.LatestTime is { } l ? ClockText(l) : NoPunchText(r)),
            "打卡次数(次)" => Make(Number(r.CheckinCount)),
            "标准工作时长(小时)" => Make(Number(r.StandardWorkSec / 3600d, 1)),
            "实际工作时长(小时)" => Make(Number(r.RegularWorkSec / 3600d, 1)),
            "假勤申请" => Make(requestText.GetValueOrDefault(date, Dash)),
            "考勤结果" => total > 0 ? Make(ExceptionResult(r), WeComCellTone.Danger) : Make(NormalResult(r, clockByDay.ContainsKey(date))),
            "异常合计(次)" => Make(Number(total), total > 0 ? WeComCellTone.Danger : null),
            "加班时长(小时)" => Make(Number(r.OvertimeSec / 3600d)),
            "打卡时间记录" => Make(clockByDay.GetValueOrDefault(date, Dash)),
            _ => null,
        };
    }

    /// <summary>
    /// 次数类（补卡次数、外勤次数）写次数，其余按接口给的 time_type 记小时或天；
    /// 同名项在整个周期里用同一单位，只要有一天按小时就按小时。
    /// </summary>
    private static List<SpColumn> SpColumns(IEnumerable<WeComDayReport> reports)
    {
        var items = reports.SelectMany(r => r.SpItems).ToList();
        return items.Select(i => i.Name).Distinct()
            .Select(n =>
            {
                var named = items.Where(i => i.Name == n).ToList();
                var unit = named.Any(i => i.Type == 2 || i.Name.EndsWith("次数", StringComparison.Ordinal)) ? SpUnit.Count
                    : named.Any(i => i.ByHours) ? SpUnit.Hours : SpUnit.Days;
                return new SpColumn(n, unit, n + unit switch { SpUnit.Count => "(次)", SpUnit.Hours => "(小时)", _ => "(天)" });
            }).ToList();
    }

    private enum SpUnit { Count, Hours, Days }

    private sealed record SpColumn(string Name, SpUnit Unit, string Header);

    private static string ExceptionResult(WeComDayReport r)
    {
        int Count(int code) => r.Exceptions.Where(e => e.Exception == code).Sum(e => e.Count);
        int Minutes(int code) => (int)Math.Round(r.Exceptions.Where(e => e.Exception == code).Sum(e => e.Duration) / 60d, MidpointRounding.AwayFromZero);

        var parts = new List<string>();
        foreach (var (code, label) in new[] { (4, "旷工"), (1, "迟到"), (2, "早退") })
            if (Count(code) > 0) parts.Add(label + Minutes(code) + "分钟");
        if (Count(3) > 0) parts.Add("缺卡" + Count(3) + "次");
        if (Count(5) > 0) parts.Add("地点异常" + Count(5) + "次");
        if (Count(6) > 0) parts.Add("设备异常" + Count(6) + "次");
        return string.Join(" ", parts);
    }

    private static string NormalResult(WeComDayReport r, bool hasClock)
        => PureRestDay(r, hasClock) ? "正常（休息）"
            : HasLeave(r) ? "正常（请假）"
            : HasKind(r, TripType) ? "正常（出差）"
            : HasKind(r, OutingType) ? "正常（外出）"
            : HasKind(r, MakeupType) ? "正常（补卡）"
            : "正常";

    private static string NoPunchText(WeComDayReport r) => r.DayType != 0 ? Dash : "未打卡";

    private static string OrDash(string? value) => string.IsNullOrEmpty(value) ? Dash : value;

    private static WeComRawTable BuildDetail(
        WeComLivePerson person, IReadOnlyList<WeComDayReport> reports, IReadOnlyList<AttributedPunch> attributed,
        IReadOnlyDictionary<DateOnly, string> requestText, TimeZoneInfo zone)
    {
        var reportByDay = reports.GroupBy(r => LocalDate(r, zone)).ToDictionary(g => g.Key, g => g.First());
        string[] names =
        {
            "日期", "姓名", "账号", "部门", "职务", "所属规则", "打卡类型", "应打卡时间", "实际打卡时间",
            "打卡状态", "打卡地点", "打卡设备", "备注内容", "备注图片", "假勤申请",
        };
        var columns = names.Select(n => new WeComRawColumn(null, n)).ToList();

        var rows = attributed.Select(x =>
        {
            var report = reportByDay.GetValueOrDefault(x.Day);
            var status = StatusText(x, report);
            var danger = !string.IsNullOrEmpty(x.Punch.ExceptionType) && !status.StartsWith("无需打卡", StringComparison.Ordinal);
            var values = new Dictionary<string, string?>
            {
                ["日期"] = DateText(x.Day),
                ["姓名"] = person.Name,
                ["账号"] = person.Account,
                ["部门"] = person.Department,
                ["职务"] = person.Title,
                ["所属规则"] = report?.GroupName ?? x.Punch.GroupName,
                ["打卡类型"] = PunchTypeText(x.Punch.CheckinType),
                ["应打卡时间"] = x.Scheduled is { } sc ? ClockText(sc, x.Day) : Dash,
                ["实际打卡时间"] = x.Missed ? Dash : ClockText(x.Actual, x.Day),
                ["打卡状态"] = status,
                ["打卡地点"] = OrDash(Location(x.Punch)),
                ["打卡设备"] = OrDash(!string.IsNullOrEmpty(x.Punch.DeviceId) ? x.Punch.DeviceId : x.Punch.WifiName),
                ["备注内容"] = OrDash(x.Punch.Notes),
                ["备注图片"] = null,
                ["假勤申请"] = requestText.GetValueOrDefault(x.Day, Dash),
            };
            var cells = columns.Select(c => (WeComRawCell?)new WeComRawCell(
                null, c.Name, values[c.Name], danger && c.Name == "打卡状态" ? WeComCellTone.Danger : null)).ToList();
            return new WeComRawTableRow(x.Day, cells);
        }).ToList();
        return new WeComRawTable(columns, rows);
    }

    private static string PunchTypeText(string checkinType) => checkinType switch
    {
        "上班打卡" => "上班",
        "下班打卡" => "下班",
        _ => checkinType,
    };

    /// <summary>
    /// 未打卡行的打卡时刻填的是排班时刻：当天有请假且日报没有异常时无需打卡（请假之外还旷工、缺卡的，这张卡可能正是原因；出差、外出企微仍算缺卡），否则写成「缺卡（应打卡时刻）」。
    /// 时间异常的分钟数优先取日报里该类异常（当天只有一次时）的时长，否则按实际与应打卡时刻相差向上取整。
    /// </summary>
    private static string StatusText(AttributedPunch x, WeComDayReport? report)
    {
        var exception = x.Punch.ExceptionType;
        if (exception.Length == 0) return "正常";
        if (x.Missed)
        {
            if (report != null && HasLeave(report) && report.Exceptions.All(e => e.Count == 0)) return "无需打卡（请假）";
            return $"缺卡（{ClockText(x.Scheduled ?? x.Actual, x.Day)}）";
        }
        if (exception.Contains(TimeException))
        {
            var isOn = x.Punch.CheckinType.Contains("上班");
            var isOff = x.Punch.CheckinType.Contains("下班");
            if (isOn || isOff)
            {
                var label = isOn ? "迟到" : "早退";
                var reported = report?.Exceptions.Where(e => e.Exception == (isOn ? 1 : 2)).ToList();
                if (reported is { } kinds && kinds.Sum(e => e.Count) == 1 && kinds.Sum(e => e.Duration) > 0)
                    return exception.Replace(TimeException, label + (int)Math.Round(kinds.Sum(e => e.Duration) / 60d, MidpointRounding.AwayFromZero) + "分钟");
                if (x.Scheduled is { } scheduled)
                {
                    var minutes = (int)Math.Ceiling((isOn ? x.Actual - scheduled : scheduled - x.Actual).TotalMinutes);
                    if (minutes > 0) return exception.Replace(TimeException, label + minutes + "分钟");
                }
            }
        }
        return exception;
    }

    private static DateOnly AttributedDay(DateTime actualLocal, DateTime? scheduled, IReadOnlyList<WeComDayReport> reports, TimeZoneInfo zone)
        => WeComPunchDayFilter.AttributedDay(actualLocal, scheduled, day => reports.Where(r => LocalDate(r, zone) == day).SelectMany(r => r.Segments));

    private static string? Location(WeComPunchDetail p)
    {
        var parts = new[] { p.LocationTitle, p.LocationDetail }.Where(x => !string.IsNullOrEmpty(x));
        var text = string.Join(" | ", parts);
        return text.Length == 0 ? null : text;
    }

    private static string DateText(DateOnly d)
        => $"{d.Year}/{d.Month:00}/{d.Day:00} 星期{WeekdayNames[(int)d.DayOfWeek]}";

    private static string ClockText(int secondsFromMidnight)
    {
        var next = secondsFromMidnight >= SecondsPerDay;
        var s = secondsFromMidnight % SecondsPerDay;
        return (next ? "次日" : "") + $"{s / 3600:00}:{s % 3600 / 60:00}";
    }

    private static string ClockText(DateTime t, DateOnly attributedDay)
        => (DateOnly.FromDateTime(t) > attributedDay ? "次日" : "") + t.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>零值写 "--"，其余最多 <paramref name="digits"/> 位小数、去掉多余的零。</summary>
    private static string Number(double value, int digits = 2)
        => value == 0 ? Dash : Math.Round(value, digits, MidpointRounding.AwayFromZero).ToString(digits == 1 ? "0.#" : "0.##", CultureInfo.InvariantCulture);
}
