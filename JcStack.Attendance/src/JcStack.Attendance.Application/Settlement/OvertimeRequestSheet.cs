using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace JcStack.Attendance.Settlement;

/// <summary>「加班申请明细」：列照 HR 月报里的加班申请明细排（A–H 是申请原文，后面是 HR 的核对列），HR 可以整块对照或复制。
/// 核对列填系统的数：实际加班时长 = 计入月报的加班，时间差 = 系统按打卡算的加班，核对备注写对比结果与核对依据；两个验证列与考勤规则列照 HR 写成公式。
/// 先列有申请的天，再列没有申请、系统算出了加班的天。</summary>
internal static class OvertimeRequestSheet
{
    public const string SheetName = "加班申请明细";

    private static readonly string[] Headers =
    {
        "姓名", "岗位", "加班时长（）", "加班产出", "加班日期", "开始时间", "结束时间", "备注", "星期", "唯一值",
        "核对备注", "实际加班时长", "验证", "最早上班时间", "最晚下班时间", "最晚下班时间", "时间差", "考勤规则", "部门", "验证"
    };

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const int DateStyle = 1;
    private const int TimeStyle = 2;

    public static MemoryStream Write(IReadOnlyList<OvertimeReviewDto> rows)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Save(zip, "xl/styles.xml", Styles());
            Save(zip, "xl/worksheets/sheet1.xml", Sheet(rows));
        }
        stream.Position = 0;
        return stream;
    }

    internal static XDocument Sheet(IReadOnlyList<OvertimeReviewDto> rows)
    {
        var sheetRows = new List<XElement> { Row(1, Headers.Select((h, i) => Text(Column(i), 1, h))) };
        for (var i = 0; i < rows.Count; i++)
        {
            var (r, n) = (rows[i], i + 2);
            var requested = Hours(r.RequestedMinutes);
            var effective = Hours(r.EffectiveMinutes) ?? 0m;
            var system = Hours(r.SystemMinutes) ?? 0m;
            var serial = (decimal)r.Date.ToDateTime(TimeOnly.MinValue).ToOADate();
            var lastPunch = OvertimeReviewExporter.Punch(r.LastPunchLocal, r.Date);
            sheetRows.Add(Row(n, new[]
            {
                Text("A", n, r.EmployeeName), Text("B", n, r.Position), Number("C", n, requested), Text("D", n, r.Output),
                Number("E", n, serial, DateStyle), Number("F", n, Time(r.RequestedStartTime), TimeStyle), Number("G", n, Time(r.RequestedEndTime), TimeStyle),
                Text("H", n, r.Remark), Text("I", n, PeriodExporter.WeekdayName(r.Date)),
                StringFormula("J", n, $"A{n}&E{n}", r.EmployeeName + serial.ToString(CultureInfo.InvariantCulture)),
                Text("K", n, ReviewNote(r)), Number("L", n, effective), BoolFormula("M", n, $"L{n}=C{n}", effective == (requested ?? 0m)),
                Text("N", n, OvertimeReviewExporter.Punch(r.FirstPunchLocal, r.Date)), Text("O", n, lastPunch), Text("P", n, lastPunch),
                Number("Q", n, system), BoolFormula("R", n, $"Q{n}=C{n}", system == (requested ?? 0m)), Text("S", n, r.DepartmentName),
                BoolFormula("T", n, $"L{n}=C{n}", effective == (requested ?? 0m))
            }.Where(c => c != null).Select(c => c!)));
        }

        return new XDocument(new XElement(Main + "worksheet",
            new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(Main + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("state", "frozen")))),
            new XElement(Main + "cols",
                new XElement(Main + "col", new XAttribute("min", 1), new XAttribute("max", Headers.Length), new XAttribute("width", 12), new XAttribute("customWidth", 1))),
            new XElement(Main + "sheetData", sheetRows)));
    }

    /// <summary>对比结果，加上核对状态；核对过的写依据与核对人。</summary>
    internal static string ReviewNote(OvertimeReviewDto r)
    {
        var comparison = OvertimeReviewExporter.ComparisonName(r.Comparison);
        if (!r.Confirmed) return comparison + "，待核对";
        if (r.Basis is not { } basis) return comparison + "，无需核对";
        var by = string.IsNullOrEmpty(r.DecidedByName) ? "" : $"（{r.DecidedByName}）";
        return $"{comparison}，{OvertimeReviewExporter.BasisName(basis)}{by}";
    }

    private static decimal? Hours(int? minutes) => minutes is { } m ? Math.Round(m / 60m, 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>Excel 的时刻是一天的分数；到次日的写成大于 1 的数，单元格仍按时刻显示。</summary>
    private static decimal? Time(TimeSpan? time) => time is { } t ? Math.Round((decimal)t.TotalDays, 10) : null;

    private static string Column(int index) => OvertimePivotSheet.ColumnName(index + 1);

    private static XElement Row(int number, IEnumerable<XElement> cells) => new(Main + "row", new XAttribute("r", number), cells);

    private static XElement? Text(string column, int row, string? text) => string.IsNullOrEmpty(text) ? null
        : new XElement(Main + "c", new XAttribute("r", column + row), new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", text)));

    private static XElement? Number(string column, int row, decimal? value, int style = 0) => value is not { } v ? null
        : new XElement(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style), new XElement(Main + "v", v.ToString(CultureInfo.InvariantCulture)));

    private static XElement StringFormula(string column, int row, string formula, string value)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("t", "str"), new XElement(Main + "f", formula), new XElement(Main + "v", value));

    private static XElement BoolFormula(string column, int row, string formula, bool value)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("t", "b"), new XElement(Main + "f", formula), new XElement(Main + "v", value ? 1 : 0));

    private static XDocument Styles() => new(new XElement(Main + "styleSheet",
        new XElement(Main + "numFmts", new XAttribute("count", 2),
            new XElement(Main + "numFmt", new XAttribute("numFmtId", 164), new XAttribute("formatCode", "yyyy/m/d")),
            new XElement(Main + "numFmt", new XAttribute("numFmtId", 165), new XAttribute("formatCode", "h:mm"))),
        new XElement(Main + "fonts", new XAttribute("count", 1), new XElement(Main + "font", new XElement(Main + "sz", new XAttribute("val", 11)), new XElement(Main + "name", new XAttribute("val", "宋体")))),
        new XElement(Main + "fills", new XAttribute("count", 1), new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "none")))),
        new XElement(Main + "borders", new XAttribute("count", 1), new XElement(Main + "border", new XElement(Main + "left"), new XElement(Main + "right"), new XElement(Main + "top"), new XElement(Main + "bottom"), new XElement(Main + "diagonal"))),
        new XElement(Main + "cellXfs", new XAttribute("count", 3),
            new XElement(Main + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0)),
            new XElement(Main + "xf", new XAttribute("numFmtId", 164), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("applyNumberFormat", 1)),
            new XElement(Main + "xf", new XAttribute("numFmtId", 165), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("applyNumberFormat", 1)))));

    private static void Save(ZipArchive zip, string path, XDocument document)
    {
        using var entry = zip.CreateEntry(path).Open();
        document.Save(entry, SaveOptions.DisableFormatting);
    }
}
