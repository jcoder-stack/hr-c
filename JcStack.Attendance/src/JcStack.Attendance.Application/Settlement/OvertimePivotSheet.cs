using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace JcStack.Attendance.Settlement;

/// <summary>「加班汇总表」：版式照 HR 月报里的加班汇总表——每人一行、每个有加班的日期一列，右侧是总计与周一至周五、周六、周日、周六日加班。
/// 右侧各列与末行总计写成求和公式（带算好的值），HR 可以像自己的表一样点开核对。</summary>
internal static class OvertimePivotSheet
{
    public const string SheetName = "加班汇总表";

    /// <param name="Hours">这个人各天的加班小时数，只含大于 0 的天。</param>
    public sealed record Person(string Name, IReadOnlyDictionary<DateOnly, decimal> Hours);

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const int DateStyle = 1;
    private const int FirstDataRow = 4;

    /// <summary>只有样式与一张工作表的最小工作簿，供 <see cref="XlsxSheetMerger.InsertFirstSheet"/> 并进月报。</summary>
    public static MemoryStream Write(IReadOnlyList<Person> people)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Save(zip, "xl/styles.xml", Styles());
            Save(zip, "xl/worksheets/sheet1.xml", Sheet(people));
        }
        stream.Position = 0;
        return stream;
    }

    internal static XDocument Sheet(IReadOnlyList<Person> people)
    {
        var dates = people.SelectMany(p => p.Hours.Keys).Distinct().OrderBy(d => d).ToList();
        // B 列起是日期，其后依次是总计、周一至周五、周六、周日、周六日
        string DateColumn(int i) => ColumnName(2 + i);
        var total = ColumnName(2 + dates.Count);
        string Extra(int i) => ColumnName(2 + dates.Count + i);
        var lastRow = FirstDataRow + people.Count;

        List<string> ColumnsOn(Func<DayOfWeek, bool> on) => dates.Select((d, i) => (d, i)).Where(x => on(x.d.DayOfWeek)).Select(x => DateColumn(x.i)).ToList();
        var weekday = ColumnsOn(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        var saturday = ColumnsOn(d => d == DayOfWeek.Saturday);
        var sunday = ColumnsOn(d => d == DayOfWeek.Sunday);

        var rows = new List<XElement>
        {
            Row(1, Text("A", 1, "求和项:实际加班时长"), Text("B", 1, "加班日期"), Text("C", 1, "星期")),
            Row(2, dates.Select((d, i) => Number(DateColumn(i), 2, (decimal)d.ToDateTime(TimeOnly.MinValue).ToOADate(), DateStyle)).Append(Text(total, 2, "总计"))),
            Row(3, new[] { Text("A", 3, "姓名") }.Concat(dates.Select((d, i) => Text(DateColumn(i), 3, WeekdayName(d))))
                .Concat(new[] { Text(Extra(1), 3, "周一至周五加班"), Text(Extra(2), 3, "周六加班"), Text(Extra(3), 3, "周日加班"), Text(Extra(4), 3, "周六日加班") }))
        };

        // 一行右侧的五个合计：公式引用本行的日期列，值按同一批数算好
        IEnumerable<XElement> Totals(int row, Func<DateOnly, decimal> hoursOn)
        {
            decimal Sum(Func<DayOfWeek, bool> on) => dates.Where(d => on(d.DayOfWeek)).Sum(hoursOn);
            var (sat, sun) = (Sum(d => d == DayOfWeek.Saturday), Sum(d => d == DayOfWeek.Sunday));
            yield return Formula(total, row, dates.Count == 0 ? "0" : $"SUM(B{row}:{DateColumn(dates.Count - 1)}{row})", dates.Sum(hoursOn));
            yield return Formula(Extra(1), row, SumOf(weekday, row), Sum(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday)));
            yield return Formula(Extra(2), row, SumOf(saturday, row), sat);
            yield return Formula(Extra(3), row, SumOf(sunday, row), sun);
            yield return Formula(Extra(4), row, $"SUM({Extra(2)}{row}:{Extra(3)}{row})", sat + sun);
        }

        for (var p = 0; p < people.Count; p++)
        {
            var (person, row) = (people[p], FirstDataRow + p);
            rows.Add(Row(row, new[] { Text("A", row, person.Name) }
                .Concat(dates.Select((d, i) => person.Hours.TryGetValue(d, out var hours) ? Number(DateColumn(i), row, hours) : null).Where(c => c != null).Select(c => c!))
                .Concat(Totals(row, d => person.Hours.GetValueOrDefault(d)))));
        }
        if (people.Count > 0)
            rows.Add(Row(lastRow, new[] { Text("A", lastRow, "总计") }
                .Concat(dates.Select((d, i) => Formula(DateColumn(i), lastRow, $"SUM({DateColumn(i)}{FirstDataRow}:{DateColumn(i)}{lastRow - 1})", people.Sum(p => p.Hours.GetValueOrDefault(d)))))
                .Concat(Totals(lastRow, d => people.Sum(p => p.Hours.GetValueOrDefault(d))))));

        return new XDocument(new XElement(Main + "worksheet",
            new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(Main + "pane", new XAttribute("xSplit", 1), new XAttribute("ySplit", 3), new XAttribute("topLeftCell", "B4"), new XAttribute("state", "frozen")))),
            new XElement(Main + "cols",
                new XElement(Main + "col", new XAttribute("min", 1), new XAttribute("max", 1), new XAttribute("width", 20), new XAttribute("customWidth", 1)),
                new XElement(Main + "col", new XAttribute("min", 2), new XAttribute("max", 2 + dates.Count + 4), new XAttribute("width", 11), new XAttribute("customWidth", 1))),
            new XElement(Main + "sheetData", rows)));
    }

    private static string SumOf(IReadOnlyList<string> columns, int row) => columns.Count == 0 ? "0" : $"SUM({string.Join(",", columns.Select(c => c + row))})";

    private static XElement Row(int number, params XElement[] cells) => Row(number, (IEnumerable<XElement>)cells);
    private static XElement Row(int number, IEnumerable<XElement> cells) => new(Main + "row", new XAttribute("r", number), cells);

    private static XElement Text(string column, int row, string text)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", text)));

    private static XElement Number(string column, int row, decimal value, int style = 0)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style), new XElement(Main + "v", value.ToString(CultureInfo.InvariantCulture)));

    private static XElement Formula(string column, int row, string formula, decimal value)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("s", 0), new XElement(Main + "f", formula), new XElement(Main + "v", value.ToString(CultureInfo.InvariantCulture)));

    internal static string ColumnName(int index)
    {
        var name = "";
        for (; index > 0; index = (index - 1) / 26) name = (char)('A' + (index - 1) % 26) + name;
        return name;
    }

    internal static string WeekdayName(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => "星期一", DayOfWeek.Tuesday => "星期二", DayOfWeek.Wednesday => "星期三", DayOfWeek.Thursday => "星期四",
        DayOfWeek.Friday => "星期五", DayOfWeek.Saturday => "星期六", _ => "星期日"
    };

    private static XDocument Styles() => new(new XElement(Main + "styleSheet",
        new XElement(Main + "numFmts", new XAttribute("count", 1), new XElement(Main + "numFmt", new XAttribute("numFmtId", 164), new XAttribute("formatCode", "yyyy/m/d"))),
        new XElement(Main + "fonts", new XAttribute("count", 1), new XElement(Main + "font", new XElement(Main + "sz", new XAttribute("val", 11)), new XElement(Main + "name", new XAttribute("val", "宋体")))),
        new XElement(Main + "fills", new XAttribute("count", 1), new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "none")))),
        new XElement(Main + "borders", new XAttribute("count", 1), new XElement(Main + "border", new XElement(Main + "left"), new XElement(Main + "right"), new XElement(Main + "top"), new XElement(Main + "bottom"), new XElement(Main + "diagonal"))),
        new XElement(Main + "cellXfs", new XAttribute("count", 2),
            new XElement(Main + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0)),
            new XElement(Main + "xf", new XAttribute("numFmtId", 164), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("applyNumberFormat", 1)))));

    private static void Save(ZipArchive zip, string path, XDocument document)
    {
        using var entry = zip.CreateEntry(path).Open();
        document.Save(entry, SaveOptions.DisableFormatting);
    }
}
