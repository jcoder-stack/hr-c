using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace JcStack.Attendance.Settlement;

/// <summary>部门考勤表的工作簿：每张表一个工作表，版式照文员的「考勤统计表」模板——每人两行（正班时长、加班时长）、每天一列，右侧合计列写成公式并带算好的值；
/// 其后是只含表上这些人的「加班汇总表」与「说明」。直接写 OpenXML：要合并单元格、公式和打印设置，MiniExcel 的表格写出给不了。</summary>
internal static class DepartmentSheetWorkbook
{
    /// <param name="Regular">每天的正班格；没有的天留空。</param>
    /// <param name="LeaveHours">合计区各假别的小时，键是表头里的假别名（事假、病假…、其他请假）。</param>
    /// <param name="Blank">认不出是谁的人：只出序号与姓名，合计区不写公式。</param>
    public sealed record Person(string Name, IReadOnlyDictionary<DateOnly, DepartmentSheetCell> Regular, IReadOnlyDictionary<DateOnly, DepartmentSheetCell> Overtime,
        IReadOnlyDictionary<string, decimal> LeaveHours, string Remark, bool Blank = false);

    public sealed record Block(string Title, IReadOnlyList<Person> People);

    /// <param name="Columns"><see cref="DepartmentSheetColumns.Optional"/> 里要出的可选列。</param>
    public sealed record Sheet(string Name, string Title, IReadOnlyList<Block> Blocks, IReadOnlyList<string> Columns);

    public const string NotesSheetName = "说明";
    public const string Legend = "标记：事假 ⊙  调休 ◆  公假 ◇  法定节假日 ▲  司龄假 ◎（加班时长单位为小时）  正常 /  旷工 ○  迟到 ∪  早退 ∩";
    public const string RegularRow = "正班时长";
    public const string OvertimeRow = "加班时长";

    /// <summary>合计区固定出的假别列，顺序即列序。</summary>
    public static readonly IReadOnlyList<string> LeaveColumns = new[] { "事假", "病假", "年假", "丧假", "调休假" };

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelUri = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = RelUri;
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    // 样式编号：0、1 留给加班汇总表（默认、日期），其余是本表的
    private const int Cell = 2, Title = 3, LegendStyle = 4, Header = 5, Remark = 6, Days = 7, BlockTitle = 8;
    private const int FirstDayColumn = 4;

    /// <param name="standardWorkdayHours">标准工作日时长（小时），出勤天数与月缺勤天数的除数。</param>
    public static MemoryStream Write(IReadOnlyList<Sheet> sheets, DateOnly month, decimal standardWorkdayHours, IReadOnlyList<(string Item, string Text)> notes)
    {
        var overtime = sheets.SelectMany(s => s.Blocks).SelectMany(b => b.People).Where(p => !p.Blank)
            .GroupBy(p => p.Name).Select(g => g.First())
            .Select(p => new OvertimePivotSheet.Person(p.Name, p.Overtime.Where(d => d.Value.Hours > 0).ToDictionary(d => d.Key, d => d.Value.Hours!.Value)))
            .Where(p => p.Hours.Count > 0).ToList();
        // 加班汇总表里「总计」在第几列：姓名一列，有加班的日期各一列
        var overtimeTotalIndex = 2 + overtime.SelectMany(p => p.Hours.Keys).Distinct().Count();

        var names = sheets.Select(s => s.Name).Append(OvertimePivotSheet.SheetName).Append(NotesSheetName).ToList();
        var worksheets = sheets.Select(s => Worksheet(s, month, standardWorkdayHours, overtimeTotalIndex)).ToList();
        var documents = worksheets.Select(w => w.Document).Append(OvertimePivotSheet.Sheet(overtime)).Append(Notes(notes)).ToList();
        var printTitles = worksheets.Select((w, i) => (i, Rows: w.TitleRows)).ToList();

        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Save(zip, "[Content_Types].xml", new XDocument(new XElement(Types + "Types",
                new XElement(Types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")),
                names.Select((_, i) => new XElement(Types + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i + 1}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))))));
            Save(zip, "_rels/.rels", new XDocument(new XElement(Package + "Relationships",
                new XElement(Package + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", RelUri + "/officeDocument"), new XAttribute("Target", "xl/workbook.xml")))));
            Save(zip, "xl/workbook.xml", new XDocument(new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel),
                new XElement(Main + "sheets", names.Select((name, i) => new XElement(Main + "sheet", new XAttribute("name", name), new XAttribute("sheetId", i + 1), new XAttribute(Rel + "id", $"rId{i + 1}")))),
                new XElement(Main + "definedNames", printTitles.Select(t => new XElement(Main + "definedName", new XAttribute("name", "_xlnm.Print_Titles"), new XAttribute("localSheetId", t.i),
                    $"{Quote(names[t.i])}!$1:${t.Rows}"))),
                // 公式带了算好的值，打开时仍让表格软件重算一遍
                new XElement(Main + "calcPr", new XAttribute("fullCalcOnLoad", 1)))));
            Save(zip, "xl/_rels/workbook.xml.rels", new XDocument(new XElement(Package + "Relationships",
                names.Select((_, i) => new XElement(Package + "Relationship", new XAttribute("Id", $"rId{i + 1}"), new XAttribute("Type", RelUri + "/worksheet"), new XAttribute("Target", $"worksheets/sheet{i + 1}.xml")))
                    .Append(new XElement(Package + "Relationship", new XAttribute("Id", $"rId{names.Count + 1}"), new XAttribute("Type", RelUri + "/styles"), new XAttribute("Target", "styles.xml"))))));
            Save(zip, "xl/styles.xml", Styles());
            for (var i = 0; i < documents.Count; i++) Save(zip, $"xl/worksheets/sheet{i + 1}.xml", documents[i]);
        }
        stream.Position = 0;
        return stream;
    }

    /// <summary>合计区的列，从左到右；可选列只在 <paramref name="columns"/> 里有时才出，位置照 HR 的表。</summary>
    internal static List<string> SummaryHeaders(IReadOnlyList<string> columns)
    {
        var headers = new List<string>
        {
            "正常出勤总时长", "加班总时长", "加班时长核对", "加班时间差", "加班时长（周一至五）", "加班时长（周六）", "加班时长（周日）",
            "出勤天数(周一至五)", "出勤天数(周一至六)", "月缺勤天数"
        };
        headers.AddRange(LeaveColumns.Select(l => l + "（小时）"));
        if (columns.Contains(DepartmentSheetColumns.Marriage)) headers.Add("婚假（小时）");
        if (columns.Contains(DepartmentSheetColumns.OtherLeave)) headers.Add("其他请假（小时）");
        headers.Add("备注（请假详情及其他情况）");
        if (columns.Contains(DepartmentSheetColumns.LeaveTotal)) headers.Add("请假总时长");
        headers.Add("签字确认");
        if (columns.Contains(DepartmentSheetColumns.HourlyWeekdays)) headers.Add("计时周一至周五出勤");
        if (columns.Contains(DepartmentSheetColumns.HourlySixDays)) headers.Add("计时周一至周六出勤");
        return headers;
    }

    internal static (XDocument Document, int TitleRows) Worksheet(Sheet sheet, DateOnly month, decimal standardWorkdayHours, int overtimeTotalIndex)
    {
        var dates = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(i => new DateOnly(month.Year, month.Month, 1).AddDays(i)).ToList();
        string DayColumn(int i) => OvertimePivotSheet.ColumnName(FirstDayColumn + i);
        var headers = SummaryHeaders(sheet.Columns);
        string Summary(string header) => OvertimePivotSheet.ColumnName(FirstDayColumn + dates.Count + headers.IndexOf(header));
        var lastColumn = OvertimePivotSheet.ColumnName(FirstDayColumn + dates.Count + headers.Count - 1);
        var lastDay = DayColumn(dates.Count - 1);
        var standard = standardWorkdayHours.ToString(CultureInfo.InvariantCulture);

        List<string> ColumnsOn(Func<DayOfWeek, bool> on) => dates.Select((d, i) => (d, i)).Where(x => on(x.d.DayOfWeek)).Select(x => DayColumn(x.i)).ToList();
        var weekdays = ColumnsOn(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        var saturdays = ColumnsOn(d => d == DayOfWeek.Saturday);
        var sundays = ColumnsOn(d => d == DayOfWeek.Sunday);
        static string SumOf(IEnumerable<string> columns, int row) => columns.Any() ? $"SUM({string.Join(",", columns.Select(c => c + row))})" : "0";

        var rows = new List<XElement>();
        var merges = new List<string>();
        var row = 1;
        rows.Add(Row(row, 30, Text("A", row, sheet.Title, Title)));
        merges.Add($"A{row}:{lastColumn}{row}");
        row++;
        rows.Add(Row(row, null, Text("A", row, Legend, LegendStyle)));
        merges.Add($"A{row}:{lastColumn}{row}");
        row++;

        var titleRows = 2;
        var multiple = sheet.Blocks.Count > 1;
        for (var b = 0; b < sheet.Blocks.Count; b++)
        {
            var block = sheet.Blocks[b];
            if (multiple)
            {
                rows.Add(Row(row, 22, Text("A", row, block.Title, BlockTitle)));
                merges.Add($"A{row}:{lastColumn}{row}");
                row++;
            }
            var header = row;
            rows.Add(Row(header, 36, new[] { Text("A", header, "序号", Header), Text("B", header, "姓名", Header), Text("C", header, "日期", Header) }
                .Concat(dates.Select((d, i) => Number(DayColumn(i), header, d.Day, Header)))
                .Concat(headers.Select(h => Text(Summary(h), header, h, Header)))));
            rows.Add(Row(header + 1, null, new[] { Text("A", header + 1, "", Header), Text("B", header + 1, "", Header), Text("C", header + 1, "星期", Header) }
                .Concat(dates.Select((d, i) => Text(DayColumn(i), header + 1, WeekdayName(d), Header)))
                .Concat(headers.Select(h => Text(Summary(h), header + 1, "", Header)))));
            merges.Add($"A{header}:A{header + 1}");
            merges.Add($"B{header}:B{header + 1}");
            merges.AddRange(headers.Select(h => $"{Summary(h)}{header}:{Summary(h)}{header + 1}"));
            if (!multiple) titleRows = header + 1;
            row = header + 2;

            for (var p = 0; p < block.People.Count; p++)
            {
                var person = block.People[p];
                var (regular, overtime) = (row, row + 1);
                var first = new List<XElement> { Number("A", regular, p + 1, Cell), Text("B", regular, person.Name, Cell), Text("C", regular, RegularRow, Cell) };
                var second = new List<XElement> { Text("A", overtime, "", Cell), Text("B", overtime, "", Cell), Text("C", overtime, OvertimeRow, Cell) };
                for (var i = 0; i < dates.Count; i++)
                {
                    first.Add(Value(DayColumn(i), regular, person.Regular.GetValueOrDefault(dates[i])));
                    second.Add(Value(DayColumn(i), overtime, person.Overtime.GetValueOrDefault(dates[i])));
                }

                decimal Hours(IReadOnlyDictionary<DateOnly, DepartmentSheetCell> cells, Func<DayOfWeek, bool> on) => dates.Where(d => on(d.DayOfWeek)).Sum(d => cells.GetValueOrDefault(d).Hours ?? 0m);
                bool Weekday(DayOfWeek d) => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
                var overtimeTotal = Hours(person.Overtime, _ => true);
                var weekdayDays = Hours(person.Regular, Weekday) / standardWorkdayHours;
                var saturdayDays = dates.Count(d => d.DayOfWeek == DayOfWeek.Saturday && (person.Regular.GetValueOrDefault(d).Hours.HasValue || person.Overtime.GetValueOrDefault(d).Hours.HasValue));
                decimal Leave(string key) => person.LeaveHours.GetValueOrDefault(key);
                // 出勤天数(周一至六)：每个周六正班格或加班格有数就计 1 天
                var sixDays = $"{Summary("出勤天数(周一至五)")}{regular}" + string.Concat(saturdays.Select(c => $"+IF(COUNT({c}{regular}:{c}{overtime})>0,1,0)"));
                string LeaveCell(string key) => $"{Summary(key + "（小时）")}{regular}";

                foreach (var h in headers)
                {
                    var column = Summary(h);
                    XElement cell = person.Blank
                        ? Text(column, regular, "", h.StartsWith("备注", StringComparison.Ordinal) ? Remark : Cell)
                        : h switch
                        {
                            "正常出勤总时长" => Formula(column, regular, $"SUM({DayColumn(0)}{regular}:{lastDay}{regular})", Hours(person.Regular, _ => true), Cell),
                            "加班总时长" => Formula(column, regular, $"SUM({DayColumn(0)}{overtime}:{lastDay}{overtime})", overtimeTotal, Cell),
                            "加班时长核对" => Formula(column, regular,
                                $"IFERROR(VLOOKUP(B{regular},{Quote(OvertimePivotSheet.SheetName)}!$A:${OvertimePivotSheet.ColumnName(overtimeTotalIndex)},{overtimeTotalIndex},FALSE),0)", overtimeTotal, Cell),
                            "加班时间差" => Formula(column, regular, $"{Summary("加班时长核对")}{regular}-{Summary("加班总时长")}{regular}", 0m, Cell),
                            "加班时长（周一至五）" => Formula(column, regular, SumOf(weekdays, overtime), Hours(person.Overtime, Weekday), Cell),
                            "加班时长（周六）" => Formula(column, regular, SumOf(saturdays, overtime), Hours(person.Overtime, d => d == DayOfWeek.Saturday), Cell),
                            "加班时长（周日）" => Formula(column, regular, SumOf(sundays, overtime), Hours(person.Overtime, d => d == DayOfWeek.Sunday), Cell),
                            "出勤天数(周一至五)" or "计时周一至周五出勤" => Formula(column, regular, $"{SumOf(weekdays, regular)}/{standard}", weekdayDays, Days),
                            "出勤天数(周一至六)" or "计时周一至周六出勤" => Formula(column, regular, sixDays, weekdayDays + saturdayDays, Days),
                            "月缺勤天数" => Formula(column, regular, $"({LeaveCell("事假")}+{LeaveCell("病假")}+{LeaveCell("丧假")})/{standard}", (Leave("事假") + Leave("病假") + Leave("丧假")) / standardWorkdayHours, Days),
                            "请假总时长" => Formula(column, regular,
                                $"SUM({string.Join(",", headers.Where(x => x.EndsWith("（小时）", StringComparison.Ordinal)).Select(x => Summary(x) + regular))})", person.LeaveHours.Values.Sum(), Cell),
                            "签字确认" => Text(column, regular, "", Cell),
                            _ when h.StartsWith("备注", StringComparison.Ordinal) => Text(column, regular, person.Remark, Remark),
                            _ => Leave(h.Replace("（小时）", "")) is var hours and > 0 ? Number(column, regular, hours, Cell) : Text(column, regular, "", Cell)
                        };
                    first.Add(cell);
                    second.Add(Text(column, overtime, "", Cell));
                    merges.Add($"{column}{regular}:{column}{overtime}");
                }
                merges.Add($"A{regular}:A{overtime}");
                merges.Add($"B{regular}:B{overtime}");
                rows.Add(Row(regular, null, first));
                rows.Add(Row(overtime, null, second));
                row += 2;
            }
            // 块与块之间空一行
            row++;
        }

        var summaryStart = FirstDayColumn + dates.Count;
        var remarkColumn = summaryStart + headers.FindIndex(h => h.StartsWith("备注", StringComparison.Ordinal));
        XElement Col(int min, int max, double width) => new(Main + "col", new XAttribute("min", min), new XAttribute("max", max), new XAttribute("width", width), new XAttribute("customWidth", 1));
        var cols = new List<XElement> { Col(1, 1, 5), Col(2, 2, 10), Col(3, 3, 9), Col(FirstDayColumn, summaryStart - 1, 4.6) };
        cols.Add(Col(summaryStart, remarkColumn - 1, 8.5));
        cols.Add(Col(remarkColumn, remarkColumn, 30));
        if (remarkColumn < summaryStart + headers.Count - 1) cols.Add(Col(remarkColumn + 1, summaryStart + headers.Count - 1, 9));

        return (new XDocument(new XElement(Main + "worksheet",
            new XElement(Main + "sheetPr", new XElement(Main + "pageSetUpPr", new XAttribute("fitToPage", 1))),
            new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0))),
            new XElement(Main + "sheetFormatPr", new XAttribute("defaultRowHeight", 18), new XAttribute("customHeight", 1)),
            new XElement(Main + "cols", cols),
            new XElement(Main + "sheetData", rows),
            new XElement(Main + "mergeCells", new XAttribute("count", merges.Count), merges.Select(m => new XElement(Main + "mergeCell", new XAttribute("ref", m)))),
            new XElement(Main + "pageMargins", new XAttribute("left", 0.3), new XAttribute("right", 0.3), new XAttribute("top", 0.4), new XAttribute("bottom", 0.4), new XAttribute("header", 0.2), new XAttribute("footer", 0.2)),
            // A4 横向，宽度缩到一页、长度不限
            new XElement(Main + "pageSetup", new XAttribute("paperSize", 9), new XAttribute("orientation", "landscape"), new XAttribute("fitToWidth", 1), new XAttribute("fitToHeight", 0)))), titleRows);
    }

    private static XDocument Notes(IReadOnlyList<(string Item, string Text)> notes)
    {
        var rows = new List<XElement> { Row(1, null, Text("A", 1, "项目", Header), Text("B", 1, "内容", Header)) };
        rows.AddRange(notes.Select((n, i) => Row(i + 2, null, Text("A", i + 2, n.Item, Remark), Text("B", i + 2, n.Text, Remark))));
        return new XDocument(new XElement(Main + "worksheet",
            new XElement(Main + "cols",
                new XElement(Main + "col", new XAttribute("min", 1), new XAttribute("max", 1), new XAttribute("width", 26), new XAttribute("customWidth", 1)),
                new XElement(Main + "col", new XAttribute("min", 2), new XAttribute("max", 2), new XAttribute("width", 110), new XAttribute("customWidth", 1))),
            new XElement(Main + "sheetData", rows)));
    }

    private static XElement Value(string column, int row, DepartmentSheetCell cell)
        => cell.Hours is { } hours ? Number(column, row, hours, Cell) : Text(column, row, cell.Text ?? "", Cell);

    private static XElement Row(int number, double? height, params XElement[] cells) => Row(number, height, (IEnumerable<XElement>)cells);
    private static XElement Row(int number, double? height, IEnumerable<XElement> cells)
        => new(Main + "row", new XAttribute("r", number), height is { } h ? new object[] { new XAttribute("ht", h), new XAttribute("customHeight", 1) } : null, cells);

    private static XElement Text(string column, int row, string text, int style)
        => text.Length == 0
            ? new XElement(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style))
            : new XElement(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style), new XAttribute("t", "inlineStr"),
                new XElement(Main + "is", new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(text))));

    private static XElement Number(string column, int row, decimal value, int style)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style), new XElement(Main + "v", value.ToString(CultureInfo.InvariantCulture)));

    private static XElement Formula(string column, int row, string formula, decimal value, int style)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("s", style), new XElement(Main + "f", formula), new XElement(Main + "v", value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>XML 不允许的控制字符去掉，否则整个文件写不出来。</summary>
    private static string Clean(string text) => new(text.Where(ch => ch is '\t' or '\n' or '\r' || !char.IsControl(ch)).ToArray());

    private static string Quote(string sheetName) => $"'{sheetName.Replace("'", "''")}'";

    private static string WeekdayName(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => "一", DayOfWeek.Tuesday => "二", DayOfWeek.Wednesday => "三", DayOfWeek.Thursday => "四",
        DayOfWeek.Friday => "五", DayOfWeek.Saturday => "六", _ => "日"
    };

    private static XDocument Styles()
    {
        XElement Font(int size, bool bold = false) => new(Main + "font", bold ? new XElement(Main + "b") : null, new XElement(Main + "sz", new XAttribute("val", size)), new XElement(Main + "name", new XAttribute("val", "宋体")));
        XElement Side(string name, bool thin) => new(Main + name, thin ? new XAttribute("style", "thin") : null, thin ? new XElement(Main + "color", new XAttribute("auto", 1)) : null);
        XElement Border(bool thin) => new(Main + "border", Side("left", thin), Side("right", thin), Side("top", thin), Side("bottom", thin), new XElement(Main + "diagonal"));
        XElement Xf(int numFmt, int font, int border, string? horizontal, bool wrap = false) => new(Main + "xf",
            new XAttribute("numFmtId", numFmt), new XAttribute("fontId", font), new XAttribute("fillId", 0), new XAttribute("borderId", border),
            new XAttribute("applyFont", 1), new XAttribute("applyBorder", 1), new XAttribute("applyNumberFormat", 1), new XAttribute("applyAlignment", 1),
            new XElement(Main + "alignment", horizontal == null ? null : new XAttribute("horizontal", horizontal), new XAttribute("vertical", "center"), wrap ? new XAttribute("wrapText", 1) : null));
        return new XDocument(new XElement(Main + "styleSheet",
            new XElement(Main + "numFmts", new XAttribute("count", 2),
                new XElement(Main + "numFmt", new XAttribute("numFmtId", 164), new XAttribute("formatCode", "yyyy/m/d")),
                new XElement(Main + "numFmt", new XAttribute("numFmtId", 165), new XAttribute("formatCode", "0.##"))),
            new XElement(Main + "fonts", new XAttribute("count", 4), Font(11), Font(10), Font(16, bold: true), Font(10, bold: true)),
            new XElement(Main + "fills", new XAttribute("count", 2),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "gray125")))),
            new XElement(Main + "borders", new XAttribute("count", 2), Border(false), Border(true)),
            new XElement(Main + "cellXfs", new XAttribute("count", 9),
                new XElement(Main + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0)),
                new XElement(Main + "xf", new XAttribute("numFmtId", 164), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("applyNumberFormat", 1)),
                Xf(0, 1, 1, "center"),
                Xf(0, 2, 0, "center"),
                Xf(0, 1, 0, "left"),
                Xf(0, 3, 1, "center", wrap: true),
                Xf(0, 1, 1, "left", wrap: true),
                Xf(165, 1, 1, "center"),
                Xf(0, 3, 0, "left"))));
    }

    private static void Save(ZipArchive zip, string path, XDocument document)
    {
        using var entry = zip.CreateEntry(path).Open();
        document.Save(entry, SaveOptions.DisableFormatting);
    }
}
