using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import.Formats;

/// <summary>HR 的加班申请明细表：姓名、岗位、加班时长、加班产出、加班日期、开始时间、结束时间、备注；这几列之后 HR 自己的核对列不读。
/// 工作表名不固定（HR 的表名带标记），按列认；「加班时长」的表头后面常带括号，按前缀认。</summary>
[ExposeServices(typeof(IImportFileFormat))]
public class OvertimeRequestFormat : IImportFileFormat<OvertimeParseResult>, ITransientDependency
{
    public const string ColName = "姓名";
    public const string ColPosition = "岗位";
    public const string ColDurationPrefix = "加班时长";
    public const string ColOutput = "加班产出";
    public const string ColDate = "加班日期";
    public const string ColStart = "开始时间";
    public const string ColEnd = "结束时间";
    public const string ColRemark = "备注";

    private static readonly string[] Required = { ColName, ColDate, ColStart, ColEnd };
    private static readonly Regex ClockRx = new(@"(?:^|\s)(\d{1,2}):(\d{2})(?::(\d{2}))?(?:\.\d+)?\s*$", RegexOptions.Compiled);

    public ImportKind Kind => ImportKind.Overtime;
    public string Name => "Hr.OvertimeRequest.v1";
    public string Expectation => $"某个 sheet 含列：{string.Join("、", Required)}、{ColDurationPrefix}";

    public bool Matches(WorkbookSignature signature) => SheetOf(signature) != null;

    public IReadOnlyList<string> SheetsUsed(WorkbookSignature signature) => new[] { SheetOf(signature)!.Value.Sheet };

    public OvertimeParseResult Parse(IWeComFileReader reader, Stream stream)
    {
        var (sheetName, duration) = SheetOf(reader.ReadSignature(stream))!.Value;
        var sheet = reader.ReadSheet(stream, sheetName, Required.Append(duration).ToList());
        var rows = new List<OvertimeRow>();
        var errors = new List<ImportRowError>();
        foreach (var r in sheet.Rows)
        {
            var name = r.Get(ColName);
            void Fail(string message) => errors.Add(new ImportRowError(r.RowNo, null, name, message));
            if (string.IsNullOrEmpty(name)) { Fail("姓名为空"); continue; }
            if (!WeComTimeParser.TryParseDate(r.Get(ColDate), out var date)) { Fail($"{ColDate}无法解析：{r.Get(ColDate)}"); continue; }
            if (!TryParseHours(r.Get(duration), out var minutes)) { Fail($"{ColDurationPrefix}不是大于 0、不超过 24 的小时数：{r.Get(duration)}"); continue; }
            if (!TryParseTimeOfDay(r.Get(ColStart), out var start)) { Fail($"{ColStart}无法解析：{r.Get(ColStart)}"); continue; }
            if (!TryParseTimeOfDay(r.Get(ColEnd), out var end)) { Fail($"{ColEnd}无法解析：{r.Get(ColEnd)}"); continue; }
            if (end <= start) end += TimeSpan.FromDays(1);
            rows.Add(new OvertimeRow(r.RowNo, name, date, start, end, minutes, r.Get(ColPosition), r.Get(ColOutput), r.Get(ColRemark)));
        }
        return new OvertimeParseResult(rows, errors);
    }

    /// <summary>时刻单元格读出来可能是「18:00」「19:59:59」、带日期的时间文本，或一天的小数（0.75 = 18:00）；Excel 里 19:59:59.971 这样的值按最近的整分算。</summary>
    public static bool TryParseTimeOfDay(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim().Replace('：', ':');
        if (decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var fraction))
        {
            if (fraction is < 0 or >= 1) return false;
            time = TimeSpan.FromMinutes((double)Math.Round(fraction * 1440m, MidpointRounding.AwayFromZero));
            return true;
        }
        var m = ClockRx.Match(normalized);
        if (!m.Success) return false;
        var (h, mi, s) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        if (h > 23 || mi > 59 || s > 59) return false;
        time = new TimeSpan(h, mi, 0) + (s >= 30 ? TimeSpan.FromMinutes(1) : TimeSpan.Zero);
        return true;
    }

    private static bool TryParseHours(string? text, out int minutes)
    {
        minutes = 0;
        if (!decimal.TryParse(text?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var hours) || hours <= 0 || hours > 24) return false;
        minutes = (int)Math.Round(hours * 60m, MidpointRounding.AwayFromZero);
        return minutes > 0;
    }

    private static (string Sheet, string DurationColumn)? SheetOf(WorkbookSignature signature)
    {
        foreach (var sheet in signature.SheetNames)
        {
            if (!signature.HasSheetWithColumns(sheet, Required)) continue;
            var duration = signature.HeaderTextsBySheet[sheet].FirstOrDefault(t => t.StartsWith(ColDurationPrefix, StringComparison.Ordinal));
            if (duration != null) return (sheet, duration);
        }
        return null;
    }
}
