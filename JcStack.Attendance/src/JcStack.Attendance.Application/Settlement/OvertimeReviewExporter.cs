using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement;

/// <summary>加班核对列表的 xlsx：「加班明细」一行一人一天，列照 HR「加班申请明细」排，后接系统加班与核对结果；「说明」写范围与各列口径。</summary>
public class OvertimeReviewExporter : ITransientDependency
{
    private static readonly string[] Headers =
    {
        "姓名", "企微账号", "部门", "计薪方式", "加班日期", "星期", "开始时间", "结束时间", "申请时长(H)", "岗位", "加班产出", "备注",
        "最早上班时间", "最晚下班时间", "考勤规则加班开始时间", "实际时长(H)", "系统加班(H)", "计入(H)", "对比", "状态", "核对依据", "核对人", "核对时间"
    };

    public virtual async Task<MemoryStream> WriteAsync(AttendancePeriod period, IReadOnlyList<OvertimeReviewDto> rows)
    {
        var sheets = new Dictionary<string, object>
        {
            ["加班明细"] = PeriodExporter.ToTable(Headers, rows.Select(Row)),
            ["说明"] = PeriodExporter.ToTable(new[] { "项目", "内容" }, Notes(period, rows.Count))
        };
        var stream = new MemoryStream();
        await MiniExcel.SaveAsAsync(stream, sheets, excelType: ExcelType.XLSX, configuration: new OpenXmlConfiguration { FreezeRowCount = 1, EnableAutoWidth = true, FastMode = true });
        stream.Position = 0;
        return stream;
    }

    /// <summary>文件离开系统后会被转发，页面上的提示跟不过去，各列口径写在文件里。</summary>
    private static IEnumerable<IReadOnlyList<object?>> Notes(AttendancePeriod period, int count) => new (string Item, string? Text)[]
    {
        ("文件", "加班核对：有加班的天，加班申请、系统按打卡算的加班与 HR 核对结果逐天对照，一行一人一天"),
        ("周期", $"{period.Code}（{period.DateFrom:yyyy-MM-dd} 至 {period.DateTo:yyyy-MM-dd}）"),
        ("导出范围", "与【加班】页签导出时已提交的筛选（状态、计薪方式、部门、日期、搜索）相同的全部天，不分页"),
        ("行数", count.ToString()),
        ("", null),
        ("开始时间、结束时间、申请时长(H)", "当天加班申请上的时段与时长；结束时刻过了零点写「次日」。没有申请的天留空"),
        ("岗位、加班产出、备注", "照抄加班申请上的内容"),
        ("最早上班时间、最晚下班时间", "当天归属窗口里最早、最晚的一张打卡；落在第二天的写「次日」，更远的写月-日。没有打卡留空"),
        ("考勤规则加班开始时间", "系统算加班时套用的加班起算时刻；当天在岗工时整天记加班时写「整天」。当天没统计加班或还没重算过时留空"),
        ("实际时长(H)", "取整前的实际加班时长（起算时刻之后的在岗时长），与系统加班对照可看出取整抹掉了多少"),
        ("系统加班(H)", "按打卡与考勤组加班规则算出的加班"),
        ("计入(H)", "计入月报的加班：核对过的按 HR 选的依据，没核对的先记系统加班"),
        ("对比", "加班申请与系统加班对比：一致、不一致；无申请即系统算出了加班但没有加班申请"),
        ("状态", "待核对：还没有核对结果；无需核对：不用 HR 定、直接按系统计；已核对：HR 定过"),
        ("核对依据", "HR 定这天时以谁为准：以系统为准、以申请为准、以文员为准、手动调整"),
        ("核对人、核对时间", "定这天的人与时间"),
        ("小时", "各时长列按小时写，保留两位小数")
    }.Select(n => (IReadOnlyList<object?>)new List<object?> { n.Item, n.Text });

    private static IReadOnlyList<object?> Row(OvertimeReviewDto r) => new List<object?>
    {
        r.EmployeeName, r.WeComAccount, r.DepartmentName, PayTypeName(r.PayType), r.Date.ToString("yyyy-MM-dd"), PeriodExporter.WeekdayName(r.Date),
        Clock(r.RequestedStartTime), Clock(r.RequestedEndTime), Hours(r.RequestedMinutes), r.Position, r.Output, r.Remark,
        Punch(r.FirstPunchLocal, r.Date), Punch(r.LastPunchLocal, r.Date), r.OvertimeWholeDay ? "整天" : Clock(r.OvertimeStartTime),
        Hours(r.MeasuredMinutes), Hours(r.SystemMinutes), Hours(r.EffectiveMinutes), ComparisonName(r.Comparison), !r.Confirmed ? "待核对" : r.Basis == null ? "无需核对" : "已核对",
        r.Basis is { } basis ? BasisName(basis) : null, r.DecidedByName, r.DecidedAt?.ToString("yyyy-MM-dd HH:mm")
    };

    private static decimal? Hours(int? minutes) => minutes is { } m ? Math.Round(m / 60m, 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>时刻（相对当天 00:00）超过一天的写「次日 HH:mm」，与 HR 表的写法一致。</summary>
    private static string? Clock(TimeSpan? time) => time is not { } t ? null : (t.Days > 0 ? "次日" : string.Empty) + new TimeSpan(t.Hours, t.Minutes, 0).ToString(@"hh\:mm");

    internal static string? Punch(DateTime? local, DateOnly date) => local is not { } t ? null
        : DateOnly.FromDateTime(t) == date ? t.ToString("HH:mm")
        : DateOnly.FromDateTime(t) == date.AddDays(1) ? "次日" + t.ToString("HH:mm")
        : t.ToString("MM-dd HH:mm");

    internal static string? PayTypeName(PayType? payType) => payType switch
    {
        PayType.Monthly => "月薪",
        PayType.GeneralHourly => "普工计时",
        PayType.Hourly => "计时",
        PayType.Piece => "计件",
        _ => null
    };

    internal static string ComparisonName(OvertimeComparison comparison) => comparison switch
    {
        OvertimeComparison.Agreed => "一致",
        OvertimeComparison.Differs => "不一致",
        _ => "无申请"
    };

    internal static string BasisName(OvertimeDecisionBasis basis) => basis switch
    {
        OvertimeDecisionBasis.System => "以系统为准",
        OvertimeDecisionBasis.Application => "以申请为准",
        OvertimeDecisionBasis.Clerk => "以文员为准",
        _ => "手动调整"
    };
}
