using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Punch;

/// <summary>一张假勤单在页签里的写法：名称 + 时长 +（起止），与导入文件里「假勤申请」列同形；补卡没有时长。</summary>
public sealed record WeComLiveRequestLine(string Name, string DurationText, string Range, DateOnly From, DateOnly To);

/// <summary>把系统里的请假、外出、出差单拼成「假勤申请」列的文字。</summary>
public static class WeComLiveRequestText
{
    public static WeComLiveRequestLine Of(LeaveRequest r, TimeZoneInfo zone)
        => new(r.Category ?? LeaveName(r.LeaveType), Duration(r.StatedDuration, r.StatedUnit),
            r.Granularity == RequestGranularity.HalfDay
                ? Parts(r.DateFrom, r.StartPart, r.DateTo, r.EndPart)
                : Clock(r.StartUtc, r.EndUtc, zone),
            r.DateFrom, r.DateTo);

    public static WeComLiveRequestLine Of(OutingRequest r, TimeZoneInfo zone)
        => new("外出", Duration(r.StatedDuration, r.StatedUnit), Clock(r.StartUtc, r.EndUtc, zone), r.DateFrom, r.DateTo);

    public static WeComLiveRequestLine Of(BusinessTripRequest r, TimeZoneInfo zone)
        => new("出差", Duration(r.StatedDuration, r.StatedUnit), Parts(r.DateFrom, r.StartPart, r.DateTo, r.EndPart), r.DateFrom, r.DateTo);

    public static WeComLiveRequestLine Of(MakeupRequest r, TimeZoneInfo zone)
    {
        var at = LocalTime.ToLocal(r.PunchTimeUtc, zone);
        return new("补卡申请", "", at.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture), r.Date, r.Date);
    }

    /// <summary>每张单落到它覆盖的每一天（限定在 [from, to]），同一天多张按传入顺序用「、」连起来。</summary>
    public static IReadOnlyDictionary<DateOnly, string> ByDay(IEnumerable<WeComLiveRequestLine> lines, DateOnly from, DateOnly to)
    {
        var perDay = new Dictionary<DateOnly, List<string>>();
        foreach (var line in lines)
        {
            var text = line.Name + line.DurationText + (line.Range.Length > 0 ? $"（{line.Range}）" : "");
            for (var d = line.From > from ? line.From : from; d <= line.To && d <= to; d = d.AddDays(1))
            {
                if (!perDay.TryGetValue(d, out var texts)) perDay[d] = texts = new List<string>();
                texts.Add(text);
            }
        }
        return perDay.ToDictionary(p => p.Key, p => string.Join("、", p.Value));
    }

    /// <summary>
    /// 把每张单开头的合并假期名（含「、」，如「事假、年假」）换成当天实际有的那个假期名；
    /// 实际名不唯一或找不到时保持原样。多张单之间也用「、」连，所以按「）、」切开再逐段处理。
    /// </summary>
    public static string ResolveMergedNames(string text, IReadOnlyCollection<string> actualNames)
        => string.Join("）、", text.Split("）、").Select(part =>
        {
            var end = part.IndexOfAny("0123456789（".ToCharArray());
            var name = end < 0 ? part : part[..end];
            if (!name.Contains('、')) return part;
            var hits = actualNames.Where(n => name.Contains(n, StringComparison.Ordinal)).Distinct().ToList();
            return hits.Count == 1 ? hits[0] + part[name.Length..] : part;
        }));

    /// <summary>用单据自带的数字，不取申请人填的原文（可能是「事假、年假8小时」这类混写）；一位小数。</summary>
    private static string Duration(decimal value, DurationUnit unit)
        => Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture) + (unit == DurationUnit.Days ? "天" : "小时");

    private static string Parts(DateOnly from, DayPart? startPart, DateOnly to, DayPart? endPart)
        => $"{Day(from)} {PartName(startPart)} - {Day(to)} {PartName(endPart)}";

    private static string Clock(DateTime? startUtc, DateTime? endUtc, TimeZoneInfo zone)
    {
        if (startUtc is not { } s || endUtc is not { } e) return "";
        var (ls, le) = (LocalTime.ToLocal(s, zone), LocalTime.ToLocal(e, zone));
        return $"{ls.Month}/{ls.Day} {ls:HH:mm} - {le.Month}/{le.Day} {le:HH:mm}";
    }

    private static string Day(DateOnly d) => $"{d.Month.ToString(CultureInfo.InvariantCulture)}/{d.Day.ToString(CultureInfo.InvariantCulture)}";

    private static string PartName(DayPart? part) => part == DayPart.Afternoon ? "下午" : "上午";

    private static string LeaveName(LeaveType type) => type switch
    {
        LeaveType.Sick => "病假",
        LeaveType.Annual => "年假",
        LeaveType.Personal => "事假",
        LeaveType.Maternity => "产假",
        LeaveType.Paternity => "陪产假",
        LeaveType.Bereavement => "丧假",
        LeaveType.Marriage => "婚假",
        LeaveType.WorkInjury => "工伤假",
        LeaveType.CompensatoryTime => "调休",
        LeaveType.CompanyAnnual => "公司年假",
        _ => "请假"
    };
}
