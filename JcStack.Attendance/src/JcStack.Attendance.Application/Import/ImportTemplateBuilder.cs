using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Formats;
using MiniExcelLibs;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import;

/// <summary>生成排班表模板：第一个 sheet 是表头加三行示例（调班、改上班、改休息），第二个 sheet 逐列写填写说明，HR 不用翻文档。
/// 列名一律引用格式类常量，模板与解析器不会漂。</summary>
public class ImportTemplateBuilder : ITransientDependency
{
    public const string GuideSheet = "填写说明";
    private const string ColColumn = "列名", ColRequired = "必填", ColNote = "说明";

    private const string DateNote = "格式 yyyy-MM-dd 或 yyyy/M/d";

    /// <summary>示例行的账号故意不像真实企微账号：HR 照抄导入时这几行因账号未建档整行失败，不会写进任何人的排班。</summary>
    public const string ExampleAccount = "示例-导入前删除本行";

    /// <summary>只有我们自己定格式的排班表有模板；企微、HR 与打卡机的表照原样读。</summary>
    public static bool HasTemplate(ImportKind kind) => kind == ImportKind.Schedule;

    public virtual string FileNameOf(ImportKind kind) => kind switch
    {
        ImportKind.Schedule => "schedule-template.xlsx",
        _ => throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", kind)
    };

    public virtual async Task<MemoryStream> BuildAsync(ImportKind kind)
    {
        var (sheetName, columns, examples, guide) = kind switch
        {
            ImportKind.Schedule => (ScheduleTemplateFormat.Sheet, ScheduleTemplateFormat.Columns, ScheduleExamples(), ScheduleGuide()),
            _ => throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", kind)
        };

        var stream = new MemoryStream();
        // 表头自己写成第一行并关掉 printHeader：MiniExcel 的表头取自数据行的键（这里是列序号），不是列名
        await MiniExcel.SaveAsAsync(stream, new Dictionary<string, object>
        {
            [sheetName] = Rows(columns, examples),
            [GuideSheet] = Rows(new[] { ColColumn, ColRequired, ColNote }, guide)
        }, printHeader: false);
        stream.Position = 0;
        return stream;
    }

    private static List<Dictionary<string, object?>> Rows(IReadOnlyList<string> header, IEnumerable<string[]>? body = null)
    {
        var rows = new List<Dictionary<string, object?>> { Cells(header) };
        if (body != null) rows.AddRange(body.Select(Cells));
        return rows;
    }

    private static Dictionary<string, object?> Cells(IReadOnlyList<string> values)
    {
        var cells = new Dictionary<string, object?>();
        for (var i = 0; i < values.Count; i++) cells[i.ToString()] = values[i];
        return cells;
    }

    /// <summary>按 <see cref="ScheduleTemplateFormat.Columns"/> 的列序；「考勤组」都留空，示例只演示排班覆盖的三种写法。</summary>
    private static List<string[]> ScheduleExamples() => new()
    {
        new[] { ExampleAccount, "示例", "2026-11-08", "2026-11-08", "", ScheduleTemplateFormat.WorkdayText, "2026-11-09", "示例：调班，11-08（周日）上班，换 11-09（周一）休息" },
        new[] { ExampleAccount, "示例", "2026-11-14", "2026-11-14", "", ScheduleTemplateFormat.WorkdayText, "", "示例：11-14（周六）改上班，班次随考勤组" },
        new[] { ExampleAccount, "示例", "2026-11-16", "2026-11-16", "", ScheduleTemplateFormat.RestDayText, "", "示例：11-16（周一）改休息" }
    };

    private static List<string[]> ScheduleGuide() => new()
    {
        Guide(ScheduleTemplateFormat.ColAccount, true, "企微账号，用来匹配已建档的员工"),
        Guide(ScheduleTemplateFormat.ColName, false, "只进导入报告供人工核对，不写库"),
        Guide(ScheduleTemplateFormat.ColFrom, true, DateNote),
        Guide(ScheduleTemplateFormat.ColTo, true, $"{DateNote}；不得早于开始日期，单行最多 {AttendanceConsts.MaxScheduleImportRowDays} 天"),
        Guide(ScheduleTemplateFormat.ColGroup, false, $"填编码或名称；填了表示这段时间该员工归这个考勤组（手工分配）。与「{ScheduleTemplateFormat.ColShift}」二选一"),
        Guide(ScheduleTemplateFormat.ColShift, false, $"填编码或名称；填了表示这段时间每天上这个班（排班覆盖）。填「{ScheduleTemplateFormat.WorkdayText}」表示每天上班、班次随考勤组；填「{ScheduleTemplateFormat.RestDayText}」表示每天改为休息日。与「{ScheduleTemplateFormat.ColGroup}」二选一"),
        Guide(ScheduleTemplateFormat.ColSwapRest, false, $"调班时填：这一行那天上班，换这一天休息（不算出勤），一行写两天。填了时一行只写一天、「{ScheduleTemplateFormat.ColShift}」填「{ScheduleTemplateFormat.WorkdayText}」或具体班次；两天要一天原本上班、一天原本不上班，且都在职"),
        Guide(ScheduleTemplateFormat.ColRemark, false, "写进排班覆盖的原因，只对班次行有效"),
        Guide("（整表）", false, "只新增不更新：区间与该员工已有的手工分配或排班覆盖重叠时整行失败；整批可回滚"),
        Guide("（示例行）", false, $"「{ScheduleTemplateFormat.Sheet}」里账号为「{ExampleAccount}」的三行是写法示例（调班、改上班、改休息），导入前删掉或改成真实的人和日期；照抄导入时这几行因账号未建档失败，不会写入")
    };

    private static string[] Guide(string column, bool required, string note) => new[] { column, required ? "是" : "否", note };
}
