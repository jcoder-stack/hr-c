using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using JcStack.Attendance.Settlement;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>弹性时长导出：版式照 HR 的「弹性时长统计」——「原始数据」一人一天一行，「分析」一人一行，合计列写成公式并带算好的值；最后是「说明」。</summary>
internal static class OvertimeMachineWorkbook
{
    public const string RawSheetName = "原始数据";
    public const string AnalysisSheetName = "分析";
    public const string NotesSheetName = "说明";

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelUri = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = RelUri;
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    /// <summary>编号即 <see cref="Styles"/> 里的顺序。</summary>
    private enum Style
    {
        Default, Center, Target, ThresholdNote, StartNote, DurationHeader, ReachedHeader, HireDate, Reached,
        Text, Time, FirstPunch, Header, TimeHeader, PlainHeader, FirstPunchHeader, MinutesHeader, SinglePunchHeader, Date, Minutes, Note
    }

    private const int MinutesPerDay = 24 * 60;
    private const int PunchColumns = 4;
    private const int FirstPersonRow = 4;
    private static readonly string[] PunchColumnNames = { "Q", "R", "S", "T" };

    public static string FileName(DateOnly from, DateOnly to)
        => FormattableString.Invariant($"弹性时长统计{from:yyyy.M.d}-") + to.ToString(from.Year == to.Year ? "M.d" : "yyyy.M.d", CultureInfo.InvariantCulture) + ".xlsx";

    /// <param name="trends">推测的月底有效时长2（分钟）与能否达到；没有的人两列留空。</param>
    /// <param name="from">导出的日期区间，写进「说明」。</param>
    public static MemoryStream Write(DateOnly from, DateOnly to, IReadOnlyList<OvertimeMachineEmployeeDays> people, IReadOnlyDictionary<Guid, OvertimeMachineTarget> targets,
        IReadOnlyDictionary<Guid, (int ProjectedMinutes, bool Reached)>? trends)
    {
        var ordered = people.OrderBy(p => Level(p, 0), StringComparer.Ordinal).ThenBy(p => Level(p, 1), StringComparer.Ordinal).ThenBy(p => Level(p, 2), StringComparer.Ordinal)
            .ThenBy(p => p.Employee.Name, StringComparer.Ordinal).ThenBy(p => p.Employee.Id).ToList();
        var sheets = new[]
        {
            (Name: RawSheetName, Document: RawSheet(ordered)), (Name: AnalysisSheetName, Document: AnalysisSheet(ordered, targets, trends ?? new Dictionary<Guid, (int, bool)>())),
            (Name: NotesSheetName, Document: NotesSheet(from, to, ordered.Count))
        };
        // 打开时停在「分析」，与 HR 的表一致
        const int activeSheet = 1;

        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Save(zip, "[Content_Types].xml", new XDocument(new XElement(Types + "Types",
                new XElement(Types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")),
                sheets.Select((_, i) => new XElement(Types + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i + 1}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))))));
            Save(zip, "_rels/.rels", new XDocument(new XElement(Package + "Relationships",
                new XElement(Package + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", RelUri + "/officeDocument"), new XAttribute("Target", "xl/workbook.xml")))));
            Save(zip, "xl/workbook.xml", new XDocument(new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel),
                new XElement(Main + "bookViews", new XElement(Main + "workbookView", new XAttribute("activeTab", activeSheet))),
                new XElement(Main + "sheets", sheets.Select((s, i) => new XElement(Main + "sheet", new XAttribute("name", s.Name), new XAttribute("sheetId", i + 1), new XAttribute(Rel + "id", $"rId{i + 1}")))),
                // 公式带了算好的值，打开时仍让表格软件重算一遍
                new XElement(Main + "calcPr", new XAttribute("fullCalcOnLoad", 1)))));
            Save(zip, "xl/_rels/workbook.xml.rels", new XDocument(new XElement(Package + "Relationships",
                sheets.Select((_, i) => new XElement(Package + "Relationship", new XAttribute("Id", $"rId{i + 1}"), new XAttribute("Type", RelUri + "/worksheet"), new XAttribute("Target", $"worksheets/sheet{i + 1}.xml"))),
                new XElement(Package + "Relationship", new XAttribute("Id", $"rId{sheets.Length + 1}"), new XAttribute("Type", RelUri + "/styles"), new XAttribute("Target", "styles.xml")))));
            Save(zip, "xl/styles.xml", Styles());
            for (var i = 0; i < sheets.Length; i++) Save(zip, $"xl/worksheets/sheet{i + 1}.xml", sheets[i].Document);
        }
        stream.Position = 0;
        return stream;
    }

    /// <summary>第三列装下三级及以下各级；没有这一级写「/」。</summary>
    private static string Level(OvertimeMachineEmployeeDays person, int index)
    {
        var levels = person.DepartmentLevels;
        return index >= levels.Count ? "/" : index < 2 ? levels[index] : string.Join("/", levels.Skip(2));
    }

    private static XDocument RawSheet(IReadOnlyList<OvertimeMachineEmployeeDays> people)
    {
        var headers = new (string Text, Style Style)[]
        {
            ("时间", Style.Header), ("星期", Style.Header), ("姓名", Style.Header), ("一级部门", Style.Header), ("二级部门", Style.Header), ("三级部门", Style.Header),
            ("职务", Style.Header), ("唯一值", Style.Header), ("所属规则", Style.Header), ("最早", Style.TimeHeader), ("最晚", Style.Header), ("判定1", Style.Header),
            ("有效时长1", Style.DurationHeader), ("判定2", Style.Header), ("有效时长2", Style.DurationHeader), ("备注", Style.PlainHeader), ("记录1", Style.FirstPunchHeader),
            ("记录2", Style.PlainHeader), ("记录3", Style.PlainHeader), ("记录4", Style.PlainHeader), ("有效时长1（分钟）", Style.MinutesHeader), ("有效时长2（分钟）", Style.MinutesHeader),
            ("非工作日只打一次卡", Style.SinglePunchHeader)
        };
        var rows = new List<XElement> { Row(1, 24, headers.Select((h, i) => Text(OvertimePivotSheet.ColumnName(i + 1), 1, h.Text, h.Style))) };
        foreach (var person in people)
            foreach (var day in person.Days.OrderBy(d => d.Date))
                rows.Add(Row(rows.Count + 1, 13.5, RawCells(person, day, rows.Count + 1)));

        return Worksheet(false, 8, 14.25, new[]
        {
            (1, 1, 11.5916666666667), (2, 3, 8), (4, 4, 12.875), (5, 5, 12.25), (6, 6, 13.25), (7, 7, 18.125), (8, 8, 14.9833333333333), (9, 9, 19.575), (10, 12, 8),
            (13, 13, 17.125), (14, 14, 8), (15, 15, 11.125), (16, 16, 15.75), (17, 18, 11.125), (19, 22, 8), (23, 23, 20.1416666666667)
        }, rows, $"A1:W{rows.Count}");
    }

    private static IEnumerable<XElement> RawCells(OvertimeMachineEmployeeDays person, MachineDay day, int row)
    {
        var employee = person.Employee;
        var serial = day.Date.ToDateTime(TimeOnly.MinValue).ToOADate();
        var midnight = day.Date.ToDateTime(TimeOnly.MinValue);
        // 次日凌晨的卡大于 1，按 h:mm 仍显示成凌晨的钟点
        double Clock(DateTime time) => (time - midnight).TotalMinutes / MinutesPerDay;
        XElement Duration(string column, int minutes) => minutes > 0 ? Number(column, row, (double)minutes / MinutesPerDay, Style.Time) : Blank(column, row, Style.Time);
        XElement Valid(string column, int minutes) => Text(column, row, minutes > 0 ? "有效" : "无效", Style.Text);

        yield return Number("A", row, serial, Style.Date);
        yield return FormulaText("B", row, $"TEXT(A{row},\"aaaa\")", OvertimePivotSheet.WeekdayName(day.Date), Style.Text);
        yield return Text("C", row, employee.Name, Style.Text);
        yield return Text("D", row, Level(person, 0), Style.Text);
        yield return Text("E", row, Level(person, 1), Style.Text);
        yield return Text("F", row, Level(person, 2), Style.Text);
        yield return Text("G", row, employee.Title, Style.Text);
        yield return FormulaText("H", row, $"C{row}&A{row}", employee.Name + serial.ToString(CultureInfo.InvariantCulture), Style.Text);
        yield return Text("I", row, person.GroupNameOf(day), Style.Text);
        yield return Number("J", row, Clock(day.IsWorkday && day.Minutes > 0 ? day.RuleStartTime!.Value : day.Punches[0]), Style.Time);
        yield return Number("K", row, Clock(day.Punches[^1]), Style.Time);
        yield return Valid("L", day.ThresholdMinutes);
        yield return Duration("M", day.ThresholdMinutes);
        yield return Valid("N", day.Minutes);
        yield return Duration("O", day.Minutes);
        yield return Text("P", row, !day.IsWorkday && day.Minutes > 0 ? "非工作日上班" : IssueName(day.Issue), Style.Time);

        for (var i = 0; i < PunchColumns; i++)
        {
            var style = i == 0 ? Style.FirstPunch : Style.Time;
            yield return i >= day.Punches.Count ? Blank(PunchColumnNames[i], row, style)
                : i == PunchColumns - 1 && day.Punches.Count > PunchColumns
                    ? Text(PunchColumnNames[i], row, string.Join("、", day.Punches.Skip(i).Select(t => PeriodExporter.ClockText(t, day.Date))), style)
                    : Number(PunchColumnNames[i], row, Clock(day.Punches[i]), style);
        }

        yield return MinutesOf("U", "M", row, day.ThresholdMinutes);
        yield return MinutesOf("V", "O", row, day.Minutes);
        if (day.Issue == OvertimeMachineIssue.SinglePunchOnRestDay) yield return Text("W", row, "✅️", Style.Default);
    }

    /// <summary>HOUR 会丢掉整天，满 24 小时的直接写数。</summary>
    private static XElement MinutesOf(string column, string duration, int row, int minutes)
        => minutes < MinutesPerDay ? Formula(column, row, $"HOUR({duration}{row})*60+MINUTE({duration}{row})", minutes, Style.Minutes) : Number(column, row, minutes, Style.Minutes);

    private static XDocument AnalysisSheet(IReadOnlyList<OvertimeMachineEmployeeDays> people, IReadOnlyDictionary<Guid, OvertimeMachineTarget> targets,
        IReadOnlyDictionary<Guid, (int ProjectedMinutes, bool Reached)> trends)
    {
        var headers = new (string Column, string Text, Style Style)[]
        {
            ("A", "一级部门", Style.Center), ("B", "二级部门", Style.Center), ("C", "三级部门", Style.Center), ("D", "姓名", Style.Center), ("E", "所属规则", Style.Center),
            ("F", "求和项:有效时长1（分钟）", Style.Center), ("G", "求和项:有效时长2（分钟）", Style.Center), ("H", "有效时长1", Style.DurationHeader), ("I", "有效时长2", Style.DurationHeader),
            ("J", "目标时长", Style.Target), ("K", "有效时长1是否达到", Style.ReachedHeader), ("L", "有效时长2是否达到", Style.ReachedHeader),
            ("M", "预计月底时长（推测）", Style.ReachedHeader), ("N", "达标趋势（推测）", Style.ReachedHeader), ("R", "入职时间", Style.HireDate)
        };
        var thresholdNote = RuleNote(people, r => r.MinLastPunch, "最晚打卡 {0} 及以后有效");
        var startNote = RuleNote(people, r => r.StartTime, "{0} 起算");
        var rows = new List<XElement>
        {
            Row(1, NoteHeight(thresholdNote, startNote), new[] { Text("F", 1, thresholdNote, Style.ThresholdNote), Text("G", 1, startNote, Style.StartNote) }),
            Row(3, 24.75, headers.Select(h => Text(h.Column, 3, h.Text, h.Style)))
        };

        OvertimeMachineEmployeeDays? previous = null;
        foreach (var person in people)
        {
            var row = FirstPersonRow + rows.Count - 2;
            rows.Add(Row(row, null, AnalysisCells(person, previous, targets.GetValueOrDefault(person.Employee.Id),
                trends.TryGetValue(person.Employee.Id, out var trend) ? trend : null, row)));
            previous = person;
        }
        var lastPersonRow = FirstPersonRow + people.Count - 1;
        var totalRow = lastPersonRow + 1;
        rows.Add(Row(totalRow, null, new[]
        {
            Text("A", totalRow, "总计", Style.Center),
            Number("F", totalRow, people.Sum(p => p.Days.Sum(d => d.ThresholdMinutes)), Style.Center),
            Number("G", totalRow, people.Sum(p => p.Days.Sum(d => d.Minutes)), Style.Center)
        }));

        var sheet = Worksheet(true, 9, 13.5, new[]
        {
            (1, 1, 13.825), (2, 2, 15.15), (3, 3, 12.2), (4, 4, 13.825), (5, 5, 25.625), (6, 6, 22.6416666666667), (7, 7, 22.3583333333333), (8, 8, 11.175),
            (9, 9, 9.84166666666667), (10, 12, 9), (13, 14, 11), (15, 16, 9), (18, 18, 11.5)
        }, rows, $"R3:R{Math.Max(lastPersonRow, 3)}");
        // O、P 是 H、I 的来数，HR 的表里隐藏
        sheet.Descendants(Main + "col").Single(c => c.Attribute("min")!.Value == "15").Add(new XAttribute("hidden", 1));
        sheet.Root!.Add(new XElement(Main + "conditionalFormatting", new XAttribute("sqref", $"K3:L{Math.Max(lastPersonRow, 3)}"),
            new XElement(Main + "cfRule", new XAttribute("type", "containsText"), new XAttribute("dxfId", 0), new XAttribute("priority", 1), new XAttribute("operator", "containsText"), new XAttribute("text", "否"),
                new XElement(Main + "formula", "NOT(ISERROR(SEARCH(\"否\",K3)))"))));
        sheet.Root!.Add(new XElement(Main + "conditionalFormatting", new XAttribute("sqref", $"N3:N{Math.Max(lastPersonRow, 3)}"),
            new XElement(Main + "cfRule", new XAttribute("type", "containsText"), new XAttribute("dxfId", 0), new XAttribute("priority", 2), new XAttribute("operator", "containsText"), new XAttribute("text", "达不到"),
                new XElement(Main + "formula", "NOT(ISERROR(SEARCH(\"达不到\",N3)))"))));
        return sheet;
    }

    /// <summary>文件离开系统后会被转发，页面上的提示跟不过去，各列口径写在文件里。</summary>
    private static XDocument NotesSheet(DateOnly from, DateOnly to, int people)
    {
        var notes = new (string Item, string? Text)[]
        {
            ("文件", "弹性时长统计：按弹性时长打卡机的刷卡表现算，与月报、日核算里的加班是两套，不进月报与封账数字"),
            ("日期", $"{from:yyyy-MM-dd} 至 {to:yyyy-MM-dd}"),
            ("导出范围", "【弹性时长】【统计】页签导出时的日期区间与筛选下的人，不分页"),
            ("人数", people.ToString(CultureInfo.InvariantCulture)),
            ("", null),
            (RawSheetName, "一人一天一行，含没算出弹性时长的天"),
            ("所属规则", "当天的考勤组；弹性时长按这个组在【起算规则】里的规则算，没有规则的组不统计"),
            ("唯一值", "姓名与日期拼成，公式"),
            ("最早", "工作日算出了弹性时长时写起算时刻，其余写当天第一张卡"),
            ("最晚", "当天最后一张卡；归到这天的次日凌晨卡照钟点显示"),
            ("判定2、有效时长2", "按实际时长算的弹性时长：工作日 = 末卡 − 起算时刻；非工作日打了两张以上的卡 = 末卡 − 首卡，规则配了午休且首末卡完整跨过午休时扣掉午休。没算出时长的天判「无效」、时长留空"),
            ("判定1、有效时长1", "在有效时长2 的基础上，末卡早于规则里「最晚卡不早于」的工作日记 0、判「无效」；没配这一项时与有效时长2 相同"),
            ("备注", "没算出弹性时长的原因；非工作日有时长的天写「非工作日上班」"),
            ("记录1 至记录4", "归到这天的卡，按时刻先后；超过 4 张时从第 4 张起都写在记录4 里"),
            ("有效时长1（分钟）、有效时长2（分钟）", "同一天的两个有效时长按分钟，公式"),
            ("非工作日只打一次卡", "非工作日只有一张卡、没有起止的天打勾"),
            ("", null),
            (AnalysisSheetName, "一人一行，按部门、姓名排，与上一行同一部门的不重复写；末行是总计。第 1 行写各考勤组的「最晚卡不早于」与起算时刻"),
            ("求和项:有效时长1（分钟）、求和项:有效时长2（分钟）", "日期区间内每天有效时长的分钟合计，是导出时算好的数，不随「" + RawSheetName + "」改动"),
            ("有效时长1、有效时长2", "上面两列折成小时，保留两位小数，公式；引用的 O、P 两列隐藏"),
            ("目标时长", "【起算规则】页签上的每月目标时长（小时），当月入职、离职的人按在职的排班工作日折算；没设置、或日期区间跨月时留空"),
            ("有效时长1是否达到、有效时长2是否达到", "小时数不小于目标时长为「是」，公式；目标时长为空时留空"),
            ("预计月底时长（推测）、达标趋势（推测）", "推测，不是结论：截止日前的有效时长2 ÷ 截止日前已过的工作日 × 本人当月全部工作日。只有区间从当月 1 日开始、本人还没达标时才有值；是否达到仍按整月目标"),
            ("入职时间", "员工的入职日期")
        };
        var rows = new List<XElement> { Row(1, null, new[] { Text("A", 1, "项目", Style.Header), Text("B", 1, "内容", Style.Header) }) };
        foreach (var (item, text) in notes)
        {
            var row = rows.Count + 1;
            rows.Add(Row(row, null, new[] { Text("A", row, item, Style.Note), Text("B", row, text, Style.Note) }));
        }
        return Worksheet(false, 9, 13.5, new[] { (1, 1, 36.0), (2, 2, 100.0) }, rows, null);
    }

    private static IEnumerable<XElement> AnalysisCells(OvertimeMachineEmployeeDays person, OvertimeMachineEmployeeDays? previous, OvertimeMachineTarget? target,
        (int ProjectedMinutes, bool Reached)? trend, int row)
    {
        // 与上一行同一部门就不重复写，照数据透视表
        var repeated = previous != null;
        for (var i = 0; i < 3; i++)
        {
            repeated = repeated && Level(previous!, i) == Level(person, i);
            if (!repeated) yield return Text(OvertimePivotSheet.ColumnName(i + 1), row, Level(person, i), Style.Center);
        }
        yield return Text("D", row, person.Employee.Name, Style.Center);
        yield return Text("E", row, person.AttendanceGroupName, Style.Center);

        var threshold = person.Days.Sum(d => d.ThresholdMinutes);
        var minutes = person.Days.Sum(d => d.Minutes);
        yield return Number("F", row, threshold, Style.Center);
        yield return Number("G", row, minutes, Style.Center);
        yield return Formula("H", row, $"ROUND(O{row}/60,2)", Hours(threshold), Style.Center);
        yield return Formula("I", row, $"ROUND(P{row}/60,2)", Hours(minutes), Style.Center);
        if (target is { Workdays: { } w }) yield return Formula("J", row, FormattableString.Invariant($"{target.MonthlyHours}/{w.All}*{w.Own}"), (double)target.Hours, Style.Target);
        else if (target != null) yield return Number("J", row, (double)target.Hours, Style.Target);
        yield return Reached("K", "H", row, threshold, target);
        yield return Reached("L", "I", row, minutes, target);
        yield return trend is { } t ? Number("M", row, Hours(t.ProjectedMinutes), Style.Target) : Blank("M", row, Style.Target);
        yield return Text("N", row, trend is { } r ? r.Reached ? "预计达到" : "预计达不到" : null, Style.Center);
        yield return Number("O", row, threshold, Style.Center);
        yield return Number("P", row, minutes, Style.Center);
        yield return person.Employee.HireDate is { } hired ? Number("R", row, hired.ToDateTime(TimeOnly.MinValue).ToOADate(), Style.HireDate) : Blank("R", row, Style.HireDate);
    }

    private static XElement Reached(string column, string hours, int row, int minutes, OvertimeMachineTarget? target)
        => FormulaText(column, row, $"IF(J{row}=\"\",\"\",IF({hours}{row}>=J{row},\"是\",\"否\"))", target == null ? "" : target.IsReached(minutes) ? "是" : "否", Style.Reached);

    private static double Hours(int minutes) => (double)Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);

    /// <summary>时刻相同的考勤组并成一行，没配这个时刻的组不列。</summary>
    private static string RuleNote(IReadOnlyList<OvertimeMachineEmployeeDays> people, Func<MachineRule, TimeSpan?> timeOf, string format)
        => string.Join("\n", people.SelectMany(p => p.Days.Where(d => d.Rule != null).Select(d => (Group: p.GroupNameOf(d), Time: timeOf(d.Rule!))))
            .Where(x => x.Group != null && x.Time != null)
            .GroupBy(x => x.Time!.Value).OrderBy(g => g.Key)
            .Select(g => string.Join("、", g.Select(x => x.Group).Distinct().OrderBy(n => n, StringComparer.Ordinal)) + "："
                + string.Format(CultureInfo.InvariantCulture, format, g.Key.ToString(@"hh\:mm", CultureInfo.InvariantCulture))));

    /// <summary>不低于 HR 表的行高；考勤组多、说明长时按每行 8 个字撑高，上限是 Excel 的行高上限。</summary>
    private static double NoteHeight(params string[] notes)
        => Math.Clamp(notes.Max(n => n.Split('\n').Sum(line => line.Length / 8 + 1)) * 18.75, 131.25, 409);

    private static string? IssueName(OvertimeMachineIssue issue) => issue switch
    {
        OvertimeMachineIssue.NoSchedule => "当天没有排班或考勤组",
        OvertimeMachineIssue.NoRule => "考勤组没有弹性时长规则",
        OvertimeMachineIssue.NotEmployed => "当天不在职",
        OvertimeMachineIssue.SinglePunchOnRestDay => "非工作日只有一张卡",
        OvertimeMachineIssue.OnlyBeforeStart => "只有起算前的卡",
        _ => null
    };

    private static XDocument Worksheet(bool selected, double defaultWidth, double defaultHeight, IEnumerable<(int Min, int Max, double Width)> columns, IEnumerable<XElement> rows, string? filter)
        => new(new XElement(Main + "worksheet",
            new XElement(Main + "sheetViews", new XElement(Main + "sheetView", selected ? new XAttribute("tabSelected", 1) : null, new XAttribute("zoomScale", 85), new XAttribute("zoomScaleNormal", 85), new XAttribute("workbookViewId", 0))),
            new XElement(Main + "sheetFormatPr", new XAttribute("defaultColWidth", defaultWidth), new XAttribute("defaultRowHeight", defaultHeight)),
            new XElement(Main + "cols", columns.Select(c => new XElement(Main + "col", new XAttribute("min", c.Min), new XAttribute("max", c.Max), new XAttribute("width", c.Width), new XAttribute("customWidth", 1)))),
            new XElement(Main + "sheetData", rows),
            filter == null ? null : new XElement(Main + "autoFilter", new XAttribute("ref", filter))));

    private static XElement Row(int number, double? height, IEnumerable<XElement> cells)
        => new(Main + "row", new XAttribute("r", number), height is { } h ? new[] { new XAttribute("ht", h), new XAttribute("customHeight", 1) } : null, cells);

    private static XElement Cell(string column, int row, Style style, params object?[] content)
        => new(Main + "c", new XAttribute("r", column + row), new XAttribute("s", (int)style), content);

    private static XElement Blank(string column, int row, Style style) => Cell(column, row, style);

    private static XElement Text(string column, int row, string? text, Style style)
        => string.IsNullOrEmpty(text) ? Blank(column, row, style) : Cell(column, row, style, new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", text)));

    private static XElement Number(string column, int row, double value, Style style) => Cell(column, row, style, new XElement(Main + "v", value));

    private static XElement Formula(string column, int row, string formula, double value, Style style) => Cell(column, row, style, new XElement(Main + "f", formula), new XElement(Main + "v", value));

    private static XElement FormulaText(string column, int row, string formula, string value, Style style)
        => Cell(column, row, style, new XAttribute("t", "str"), new XElement(Main + "f", formula), new XElement(Main + "v", value));

    private static XDocument Styles()
    {
        // 主题色在这里写成算好的 RGB：工作簿不带主题文件
        XElement Font(int size, string name, string? rgb = null) => new(Main + "font", new XElement(Main + "sz", new XAttribute("val", size)),
            rgb == null ? null : new XElement(Main + "color", new XAttribute("rgb", rgb)), new XElement(Main + "name", new XAttribute("val", name)));
        XElement Pattern(string type) => new(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", type)));
        XElement Solid(string rgb) => new(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "solid"),
            new XElement(Main + "fgColor", new XAttribute("rgb", rgb)), new XElement(Main + "bgColor", new XAttribute("indexed", 64))));
        XElement Border(bool sides, bool left) => new(Main + "border", new[] { "left", "right", "top", "bottom" }.Select(side
            => sides && (left || side != "left") ? new XElement(Main + side, new XAttribute("style", "thin"), new XElement(Main + "color", new XAttribute("auto", 1))) : new XElement(Main + side)), new XElement(Main + "diagonal"));
        XElement Xf(int format = 0, int font = 0, int fill = 0, int border = 0, bool center = true, bool wrap = false) => new(Main + "xf",
            new XAttribute("numFmtId", format), new XAttribute("fontId", font), new XAttribute("fillId", fill), new XAttribute("borderId", border), new XAttribute("xfId", 0),
            new XAttribute("applyNumberFormat", 1), new XAttribute("applyFont", 1), new XAttribute("applyFill", 1), new XAttribute("applyBorder", 1), new XAttribute("applyAlignment", 1),
            new XElement(Main + "alignment", center ? new XAttribute("horizontal", "center") : null, new XAttribute("vertical", "center"), wrap ? new XAttribute("wrapText", 1) : null));
        XElement List(string name, params XElement[] items) => new(Main + name, new XAttribute("count", items.Length), items);
        XElement Format(int id, string code) => new(Main + "numFmt", new XAttribute("numFmtId", id), new XAttribute("formatCode", code));

        const int twoDecimals = 176, date = 177, time = 178, whole = 179;
        const int large = 1, gray10 = 2, song10 = 3, red = 4, arial = 5, song12 = 6;
        const int thresholdFill = 2, startFill = 3, yellow = 4, teal = 5, white = 6;
        const int box = 1, noLeft = 2;
        var xfs = new Dictionary<Style, XElement>
        {
            [Style.Default] = Xf(center: false),
            [Style.Center] = Xf(),
            [Style.Target] = Xf(twoDecimals, center: false),
            [Style.ThresholdNote] = Xf(time, large, thresholdFill, wrap: true),
            [Style.StartNote] = Xf(time, large, startFill, wrap: true),
            [Style.DurationHeader] = Xf(time, gray10, yellow, box, wrap: true),
            [Style.ReachedHeader] = Xf(0, song10, teal, wrap: true),
            [Style.HireDate] = Xf(date, border: box),
            [Style.Reached] = Xf(font: red),
            [Style.Text] = Xf(font: arial, border: box),
            [Style.Time] = Xf(time, arial, border: box),
            [Style.FirstPunch] = Xf(time, arial, border: noLeft),
            [Style.Header] = Xf(0, gray10, white, box, wrap: true),
            [Style.TimeHeader] = Xf(time, gray10, white, box, wrap: true),
            [Style.PlainHeader] = Xf(font: song12, border: box),
            [Style.FirstPunchHeader] = Xf(font: song12, border: noLeft),
            [Style.MinutesHeader] = Xf(whole, gray10, yellow, box, wrap: true),
            [Style.SinglePunchHeader] = Xf(font: song12, fill: teal),
            [Style.Date] = Xf(date, arial, border: box),
            [Style.Minutes] = Xf(whole, arial),
            [Style.Note] = Xf(center: false, wrap: true)
        };
        return new XDocument(new XElement(Main + "styleSheet",
            List("numFmts", Format(twoDecimals, "0.00_ "), Format(date, "yyyy/m/d;@"), Format(time, "h:mm;@"), Format(whole, "0_ ")),
            List("fonts", Font(11, "宋体"), Font(14, "宋体"), Font(10, "宋体", "FF808080"), Font(10, "宋体"), Font(10, "Arial", "FF9C0006"), Font(10, "Arial"), Font(12, "宋体")),
            List("fills", Pattern("none"), Pattern("gray125"), Solid("FFE3F2D9"), Solid("FFC8E5B3"), Solid("FFFFFF00"), Solid("FFA9E9E4"), Solid("FFFFFFFF")),
            List("borders", Border(false, false), Border(true, true), Border(true, false)),
            List("cellStyleXfs", new XElement(Main + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0))),
            List("cellXfs", xfs.OrderBy(x => x.Key).Select(x => x.Value).ToArray()),
            List("cellStyles", new XElement(Main + "cellStyle", new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0))),
            List("dxfs", new XElement(Main + "dxf", new XElement(Main + "font", new XElement(Main + "color", new XAttribute("rgb", "FF9C0006"))),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "solid"), new XElement(Main + "bgColor", new XAttribute("rgb", "FFFFC7CE"))))))));
    }

    private static void Save(ZipArchive zip, string path, XDocument document)
    {
        using var entry = zip.CreateEntry(path).Open();
        document.Save(entry, SaveOptions.DisableFormatting);
    }
}
