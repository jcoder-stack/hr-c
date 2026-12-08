using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Settlement;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Schedule;

/// <summary>排班异常的 xlsx：按考勤组汇总、没排班有打卡（一行一人天，带核对状态）、班次与打卡不符（一人一行）、逐天明细、说明。</summary>
public class ScheduleAnomalyExporter : ITransientDependency
{
    private const string NoScheduleText = "没有排班";
    private static readonly string[] SummaryHeaders = { "考勤组", "没排班有打卡（人）", "没排班有打卡（天）", "班次与打卡不符（人）", "班次与打卡不符（天）", "合计人数" };
    private static readonly string[] PersonHeaders = { "姓名", "企微账号", "部门", "考勤组", "当前排班", "日期", "天数" };
    private static readonly string[] OffScheduleHeaders = { "日期", "星期", "姓名", "企微账号", "部门", "考勤组", "当天排班", "打卡", "状态", "核对原因", "核对人" };
    private static readonly string[] DetailHeaders = { "日期", "星期", "类型", "姓名", "企微账号", "部门", "考勤组", "当天排班", "打卡", "说明" };

    /// <param name="offSchedule">没排班有打卡的每个人天，含已核对不改的。</param>
    public virtual async Task<MemoryStream> WriteAsync(ScheduleAnomalySummaryDto summary, IReadOnlyList<ScheduleAnomalyEntry> offSchedule,
        IReadOnlyList<ScheduleAnomalyPersonDto> shiftMismatch, IReadOnlyList<ScheduleAnomalyEntry> entries, IReadOnlyList<DateOnly> dates, DateTime generatedLocal)
    {
        var sheets = new Dictionary<string, object>
        {
            ["按考勤组汇总"] = PeriodExporter.ToTable(SummaryHeaders, summary.Groups.Select(g => (IReadOnlyList<object?>)new List<object?>
            {
                g.NoSchedule ? NoScheduleText : g.GroupName, g.OffSchedulePeople, g.OffScheduleDays, g.ShiftMismatchPeople, g.ShiftMismatchDays, g.People
            })),
            ["没排班有打卡"] = PeriodExporter.ToTable(OffScheduleHeaders, offSchedule
                .OrderBy(e => e.Day.Date).ThenBy(e => e.Departments ?? string.Empty, StringComparer.Ordinal).ThenBy(e => e.WeComAccount ?? string.Empty, StringComparer.Ordinal)
                .Select(OffScheduleRow)),
            ["班次与打卡不符"] = PeriodExporter.ToTable(PersonHeaders, shiftMismatch.Select(PersonRow)),
            ["逐天明细"] = PeriodExporter.ToTable(DetailHeaders, entries.OrderBy(e => e.Day.Date).ThenBy(e => e.Kind).ThenBy(e => e.EmployeeName, StringComparer.Ordinal)
                .Select(e => (IReadOnlyList<object?>)new List<object?>
                {
                    e.Day.Date.ToString("yyyy-MM-dd"), PeriodExporter.WeekdayName(e.Day.Date), KindName(e.Kind), e.EmployeeName, e.WeComAccount, e.Departments, e.GroupName,
                    DescribeSchedule(e.Day), PunchText(e.Day), e.Day.Verdict
                })),
            ["说明"] = PeriodExporter.ToTable(new[] { "项目", "内容" }, Notes(dates, generatedLocal))
        };
        var stream = new MemoryStream();
        await MiniExcel.SaveAsAsync(stream, sheets, excelType: ExcelType.XLSX, configuration: new OpenXmlConfiguration { FreezeRowCount = 1, EnableAutoWidth = true, FastMode = true });
        stream.Position = 0;
        return stream;
    }

    private static IReadOnlyList<object?> PersonRow(ScheduleAnomalyPersonDto p) => new List<object?>
    {
        p.EmployeeName, p.WeComAccount, p.Departments, p.AttendanceGroupName,
        string.Join("、", p.Days.Select(DescribeSchedule).Distinct()), DateRanges(p.Days.Select(d => d.Date).ToList()), p.Days.Count
    };

    private static IReadOnlyList<object?> OffScheduleRow(ScheduleAnomalyEntry e) => new List<object?>
    {
        e.Day.Date.ToString("yyyy-MM-dd"), PeriodExporter.WeekdayName(e.Day.Date), e.EmployeeName, e.WeComAccount, e.Departments, e.GroupName,
        DescribeSchedule(e.Day), PunchText(e.Day),
        e.Review == null ? "待处理" : "已核对不改",
        e.Review is { } review ? ReasonName(review.Reason) + (review.Note is { } note ? "：" + note : string.Empty) : null,
        e.Review?.ReviewerName
    };

    /// <summary>归这天、时刻落在次日的卡（夜班零点后）写「次日 HH:mm」，免得读成当天凌晨。</summary>
    private static string PunchText(ScheduleAnomalyDayDto day)
        => string.Join(" ", day.PunchTimesLocal.Select(t => (DateOnly.FromDateTime(t) > day.Date ? "次日 " : string.Empty) + t.ToString("HH:mm")));

    private static string ReasonName(OffScheduleReason reason) => reason switch
    {
        OffScheduleReason.Overtime => "加班",
        OffScheduleReason.Incidental => "偶然打卡",
        _ => "其他"
    };

    private static string KindName(ScheduleAnomalyKind kind) => kind == ScheduleAnomalyKind.OffSchedule ? "没排班有打卡" : "班次与打卡不符";

    private static string DescribeSchedule(ScheduleAnomalyDayDto day) => day.ScheduleKind switch
    {
        null => NoScheduleText,
        DayKind.ScheduledWorkday => day.ShiftName ?? "上班",
        DayKind.RestDay => "休息日",
        DayKind.PublicHoliday => "法定节假日",
        DayKind.CompanyHoliday => "公司假日",
        DayKind.CompensatoryRest => "调休",
        DayKind.PaidRestDay => "调休（算出勤）",
        _ => day.ScheduleKind.ToString()!
    };

    /// <summary>连续的日子合成一段：「07-01~07-18、07-20」。</summary>
    public static string DateRanges(IReadOnlyList<DateOnly> dates)
    {
        var parts = new List<string>();
        var sorted = dates.Distinct().Order().ToList();
        for (var i = 0; i < sorted.Count;)
        {
            var j = i;
            while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j].AddDays(1)) j++;
            parts.Add(i == j ? $"{sorted[i]:MM-dd}" : $"{sorted[i]:MM-dd}~{sorted[j]:MM-dd}");
            i = j + 1;
        }
        return string.Join("、", parts);
    }

    private static IEnumerable<IReadOnlyList<object?>> Notes(IReadOnlyList<DateOnly> dates, DateTime generatedLocal)
        => new (string, string)[]
        {
            ("日期范围", dates.Count == 0 ? "无" : $"{dates[0]:yyyy-MM-dd} ~ {dates[^1]:yyyy-MM-dd}（周期内到今天）"),
            ("生成时间", generatedLocal.ToString("yyyy-MM-dd HH:mm")),
            ("没排班有打卡", "休息日、法定节假日、公司假日或没有排班，却有打卡：这些卡不在本人任何工作日班次的归属窗口内（含前一天跨零点夜班的窗口）"),
            ("班次与打卡不符", "排的是上班，但被挑作上班卡的是员工自己的下班卡（或反过来）：多半是轮班、临时调班没登记。这几天整天不计出勤、工时、请假、外出、出差，按排班算的迟到、早退、缺卡、旷工也不计；改排班或确认无误后计入"),
            ("怎么处理", "把这些天排成实际的班次后重算；排班本来就对的，在当日详情里逐天确认无误（确认后按排班计入）；没排班有打卡确实不用排班的，标为已核对不改（不影响任何数字）"),
            ("已核对不改", "核对时记下了当天没排上班的卡；之后补卡、作废或导入新卡使这些卡变了，就回到待处理"),
            ("人数", "同一人多天、两类都有，只算一人；汇总只算待处理，已核对不改的不计")
        }.Select(n => (IReadOnlyList<object?>)new List<object?> { n.Item1, n.Item2 });
}
