using System;
using System.Collections.Generic;
using System.IO;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

/// <summary>我们自己定的排班表模板：一行一个人一段日期，考勤组行落成手工分配，班次行落成逐日排班覆盖。列名同时供模板生成器引用。</summary>
[ExposeServices(typeof(IImportFileFormat))]
public class ScheduleTemplateFormat : IImportFileFormat<ScheduleParseResult>, ITransientDependency
{
    public const string Sheet = "排班表";
    public const string ColAccount = "账号";
    public const string ColName = "姓名";
    public const string ColFrom = "开始日期";
    public const string ColTo = "结束日期";
    public const string ColGroup = "考勤组";
    public const string ColShift = "班次";
    public const string ColRemark = "备注";
    /// <summary>选填：这一行的那天上班，换这一天休息（调班），一行写两天。</summary>
    public const string ColSwapRest = "对调休息日";

    /// <summary>班次列填这个字面量表示该日改为休息日。</summary>
    public const string RestDayText = "休息";

    /// <summary>班次列填这个字面量表示该日上班、随考勤组：班次按那天所在的组取。</summary>
    public const string WorkdayText = "上班";

    public static readonly string[] Columns = { ColAccount, ColName, ColFrom, ColTo, ColGroup, ColShift, ColSwapRest, ColRemark };
    private static readonly string[] Required = { ColAccount, ColFrom, ColTo };

    public ImportKind Kind => ImportKind.Schedule;
    public string Name => "Template.Schedule.v1";
    public string Expectation => $"sheet「{Sheet}」含列：{string.Join("、", Required)}";

    public bool Matches(WorkbookSignature signature) => signature.HasSheetWithColumns(Sheet, Required);

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature) => new[] { Sheet };

    public string? DiagnoseNearMiss(WorkbookSignature signature) => FormatDiagnosis.FixedSheet(signature, Sheet, Required, Kind);

    public ScheduleParseResult Parse(IWeComFileReader reader, Stream stream)
    {
        var sheet = reader.ReadSheet(stream, Sheet, Required);
        var rows = new List<ScheduleRow>();
        var errors = new List<ImportRowError>();

        foreach (var r in sheet.Rows)
        {
            var account = r.Get(ColAccount);
            if (string.IsNullOrEmpty(account)) { errors.Add(new ImportRowError(r.RowNo, null, null, "账号为空")); continue; }
            if (!WeComTimeParser.TryParseDate(r.Get(ColFrom), out var from)) { errors.Add(new ImportRowError(r.RowNo, null, account, $"{ColFrom}无法解析：{r.Get(ColFrom)}")); continue; }
            if (!WeComTimeParser.TryParseDate(r.Get(ColTo), out var to)) { errors.Add(new ImportRowError(r.RowNo, null, account, $"{ColTo}无法解析：{r.Get(ColTo)}")); continue; }
            if (to < from) { errors.Add(new ImportRowError(r.RowNo, null, account, $"{ColTo} {to:yyyy-MM-dd} 早于{ColFrom} {from:yyyy-MM-dd}")); continue; }

            DateOnly? swapRest = null;
            var swapText = r.Get(ColSwapRest);
            if (!string.IsNullOrWhiteSpace(swapText))
            {
                if (!WeComTimeParser.TryParseDate(swapText, out var parsedSwap)) { errors.Add(new ImportRowError(r.RowNo, null, account, $"{ColSwapRest}无法解析：{swapText}")); continue; }
                swapRest = parsedSwap;
            }

            rows.Add(new ScheduleRow(r.RowNo, account, r.Get(ColName), from, to, r.Get(ColGroup), r.Get(ColShift), r.Get(ColRemark), swapRest));
        }

        return new ScheduleParseResult(rows, errors);
    }
}
