using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement.FrontlineReconcile;

/// <summary>文员统计表的一格：原样文字回显；写了小时数的有 Hours，符号进 Marks；离职、入职这类文字两样都没有。</summary>
public sealed record FrontlineCell(string Text, decimal? Hours, ClerkMarks Marks)
{
    public static readonly FrontlineCell Empty = new("", null, ClerkMarks.None);

    private static readonly Dictionary<char, ClerkMarks> Symbols = new()
    {
        ['⊙'] = ClerkMarks.PersonalLeave, ['◆'] = ClerkMarks.CompensatoryLeave, ['◇'] = ClerkMarks.PublicLeave, ['▲'] = ClerkMarks.Holiday,
        ['◎'] = ClerkMarks.SeniorityLeave, ['/'] = ClerkMarks.Normal, ['○'] = ClerkMarks.Absent, ['∪'] = ClerkMarks.Late, ['∩'] = ClerkMarks.EarlyLeave
    };

    public static FrontlineCell Parse(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return Empty;
        var marks = ClerkMarks.None;
        var rest = new System.Text.StringBuilder();
        foreach (var ch in text)
        {
            if (Symbols.TryGetValue(ch, out var mark)) marks |= mark;
            else if (!char.IsWhiteSpace(ch)) rest.Append(ch);
        }
        if (rest.Length == 0) return new FrontlineCell(text, null, marks);
        if (decimal.TryParse(rest.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var hours) && hours >= 0)
            return new FrontlineCell(text, hours, marks);
        // 「9/28离职」之类的文字：里面的 / 不是正常的标记
        return new FrontlineCell(text, null, ClerkMarks.None);
    }
}

/// <summary>文员表合计列里比对的假别，小时。</summary>
public static class FrontlineLeaveColumns
{
    public static readonly IReadOnlyList<(string Key, LeaveType Type)> All = new[]
    {
        ("事假", LeaveType.Personal), ("病假", LeaveType.Sick), ("年假", LeaveType.Annual), ("丧假", LeaveType.Bereavement), ("调休假", LeaveType.CompensatoryTime)
    };
}

/// <param name="Leaves">合计列里各假别的小时：列在表里、格子是空的为 0；列不在表里的不在字典里；格子读不成数字的为 null。</param>
/// <param name="Overtime">紧跟在正班行下面的「加班时长」行，每天的小时数；当天所在组统计加班时与系统加班比，不统计的只用来认出文员把工时记在了加班行。</param>
/// <param name="Block">这个人在表里的第几块（从 0 起）：一张表里每重复一次表头算新的一块。</param>
public sealed record FrontlinePerson(string Name, IReadOnlyDictionary<DateOnly, FrontlineCell> Days, IReadOnlyDictionary<string, (string Text, decimal? Hours)> Leaves,
    IReadOnlyDictionary<DateOnly, decimal>? Overtime = null, int Block = 0)
{
    public decimal OvertimeOn(DateOnly date) => Overtime?.GetValueOrDefault(date) ?? 0m;
}

/// <summary>读出的一张工作表。<paramref name="Month"/> 为空表示认不出月份，原因在 <paramref name="Problem"/>；<paramref name="Note"/> 是认出了但要提醒 HR 的事。</summary>
/// <param name="BlockTitles">各块表头上方的那行标题，下标即 <see cref="FrontlinePerson.Block"/>；早先保存的内容没有记，为空。</param>
/// <param name="Columns">表头里出现的可选合计列（<see cref="DepartmentSheetColumns.Optional"/> 里的键）；早先保存的内容没有记，为空。</param>
public sealed record FrontlineSheet(string SheetName, string Title, DateOnly? Month, string? Problem, IReadOnlyList<FrontlinePerson> People, string? Note = null,
    IReadOnlyList<string>? BlockTitles = null, IReadOnlyList<string>? Columns = null);

public static class FrontlineSheetParser
{
    /// <summary>表头前的标题行最多往下找这么多行（技术上限）。</summary>
    private const int HeaderSearchRows = 10;

    private static readonly Regex YearMonth = new(@"(20\d{2})\s*(?:年|\.|-|/|\s)\s*(\d{1,2})(?!\d)", RegexOptions.Compiled);
    private static readonly Regex SheetMonth = new(@"(?:(20\d{2})\s*(?:年|\.|-)?\s*)?(\d{1,2})\s*月", RegexOptions.Compiled);
    private static readonly Regex DayNumber = new(@"^\d{1,2}$", RegexOptions.Compiled);
    private static readonly string[] Weekdays = { "日", "一", "二", "三", "四", "五", "六" };

    /// <summary>按行读出的一张表（单元格保留原类型：字符串、数字或日期）解析成人与每天的格子。</summary>
    public static FrontlineSheet Parse(string sheetName, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var headerIndex = -1;
        for (var i = 0; i < Math.Min(rows.Count, HeaderSearchRows) && headerIndex < 0; i++)
            if (rows[i].Any(c => Text(c) == "姓名")) headerIndex = i;
        if (headerIndex < 0) return new FrontlineSheet(sheetName, "", null, "没有找到「姓名」列，不像考勤统计表", Array.Empty<FrontlinePerson>());

        var header = rows[headerIndex];
        var title = string.Join(" ", rows.Take(headerIndex).SelectMany(r => r).Select(Text).Where(t => t.Length > 0));
        var nameCol = IndexOf(header, "姓名");
        var kindCol = IndexOf(header, "日期");
        if (kindCol < 0) return new FrontlineSheet(sheetName, title, null, "没有找到「日期」列，不像考勤统计表", Array.Empty<FrontlinePerson>());

        var weekdayRow = headerIndex + 1 < rows.Count && Text(At(rows[headerIndex + 1], kindCol)) == "星期" ? rows[headerIndex + 1] : null;
        var month = ResolveMonth(sheetName, title, header, weekdayRow, out var problem, out var note);
        if (month is not { } first) return new FrontlineSheet(sheetName, title, null, problem, Array.Empty<FrontlinePerson>());

        var dayCols = DayColumns(header, first);
        var leaveCols = FrontlineLeaveColumns.All
            .Select(l => (l.Key, Col: Enumerable.Range(0, header.Count).FirstOrDefault(i => Normalize(Text(header[i])).StartsWith(l.Key, StringComparison.Ordinal), -1)))
            .Where(x => x.Col >= 0).ToList();

        var columns = DepartmentSheetColumns.Optional
            .Where(key => header.Any(c => Normalize(Text(c)).StartsWith(key, StringComparison.Ordinal))).ToList();
        var blockTitles = new List<string> { BlockTitle(rows, headerIndex) };
        var people = new List<FrontlinePerson>();
        for (var r = headerIndex + 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (Text(At(row, nameCol)) == "姓名") { blockTitles.Add(BlockTitle(rows, r)); continue; }
            if (Text(At(row, kindCol)) != "正班时长") continue;
            var name = Normalize(Text(At(row, nameCol)));
            if (name.Length == 0) continue;
            var days = dayCols.ToDictionary(d => d.Date, d => FrontlineCell.Parse(Text(At(row, d.Col))));
            var leaves = leaveCols.ToDictionary(l => l.Key, l =>
            {
                var text = Text(At(row, l.Col));
                return (text, LeaveHours(text));
            });
            var overtimeRow = r + 1 < rows.Count && Text(At(rows[r + 1], kindCol)) == "加班时长" ? rows[r + 1] : null;
            var overtime = overtimeRow == null ? null : dayCols
                .Select(d => (d.Date, Hours: FrontlineCell.Parse(Text(At(overtimeRow, d.Col))).Hours))
                .Where(d => d.Hours > 0).ToDictionary(d => d.Date, d => d.Hours!.Value);
            people.Add(new FrontlinePerson(name, days, leaves, overtime, blockTitles.Count - 1));
        }
        return new FrontlineSheet(sheetName, title, first, null, people, note, blockTitles, columns);
    }

    /// <summary>表头行上方最近的一行标题：跳过空行、标记说明行与只写年月数字的行，再往上遇到人的行就停。</summary>
    private static string BlockTitle(IReadOnlyList<IReadOnlyList<object?>> rows, int headerIndex)
    {
        for (var r = headerIndex - 1; r >= 0; r--)
        {
            var texts = rows[r].Select(Text).Where(t => t.Length > 0).ToList();
            if (texts.Count == 0) continue;
            if (texts.Any(t => t is "正班时长" or "加班时长")) break;
            if (texts.Any(t => t.Contains('⊙')) || texts.All(t => decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out _))) continue;
            return texts[0];
        }
        return "";
    }

    /// <summary>候选月份取标题与表名里写的（表名常常没改，标题也会抄错），用「星期」行核对：1 号的星期对得上的那个才算。
    /// 没有星期行、或星期行与哪个候选都对不上（模板的星期没改）时以标题为准，后者给出提醒。表头本身写的是日期时直接用日期。</summary>
    private static DateOnly? ResolveMonth(string sheetName, string title, IReadOnlyList<object?> header, IReadOnlyList<object?>? weekdayRow, out string? problem, out string? note)
    {
        problem = null;
        note = null;
        var dated = header.Select(AsDate).Where(d => d.HasValue).Select(d => d!.Value).ToList();
        if (dated.Count > 0)
            return dated.GroupBy(d => new DateOnly(d.Year, d.Month, 1)).OrderByDescending(g => g.Count()).First().Key;

        var candidates = new List<DateOnly>();
        foreach (Match m in YearMonth.Matches(title)) Add(candidates, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        var fromTitle = candidates.Count > 0 ? candidates[0] : (DateOnly?)null;
        var year = candidates.Select(c => c.Year).DefaultIfEmpty(0).First();
        foreach (Match m in SheetMonth.Matches(sheetName))
            Add(candidates, m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : year, int.Parse(m.Groups[2].Value));
        foreach (Match m in YearMonth.Matches(sheetName)) Add(candidates, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        if (candidates.Count == 0) { problem = "标题和表名里都没写年月"; return null; }

        var dayOneCol = Enumerable.Range(0, header.Count).FirstOrDefault(i => Text(header[i]) == "1", -1);
        var weekday = weekdayRow == null || dayOneCol < 0 ? "" : WeekdayText(At(weekdayRow, dayOneCol));
        if (weekday.Length == 0) return candidates[0];
        foreach (var c in candidates)
            if (Weekdays[(int)c.DayOfWeek] == weekday) return c;
        if (fromTitle is { } titled)
        {
            note = $"星期行与标题、表名写的月份都对不上，按标题认作 {titled.Year}年{titled.Month}月";
            return titled;
        }
        problem = $"表名写的月份（{string.Join("、", candidates.Select(c => $"{c.Year}年{c.Month}月"))}）与星期行对不上，标题里也没写年月";
        return null;
    }

    private static void Add(List<DateOnly> list, int year, int month)
    {
        if (year < 2000 || month is < 1 or > 12) return;
        var d = new DateOnly(year, month, 1);
        if (!list.Contains(d)) list.Add(d);
    }

    private static List<(DateOnly Date, int Col)> DayColumns(IReadOnlyList<object?> header, DateOnly month)
    {
        var days = new List<(DateOnly, int)>();
        var last = month.AddMonths(1).AddDays(-1).Day;
        for (var i = 0; i < header.Count; i++)
        {
            if (AsDate(header[i]) is { } date)
            {
                if (date.Year == month.Year && date.Month == month.Month) days.Add((date, i));
            }
            else if (DayNumber.IsMatch(Text(header[i])) && int.Parse(Text(header[i])) is var day && day >= 1 && day <= last)
                days.Add((new DateOnly(month.Year, month.Month, day), i));
        }
        return days.GroupBy(d => d.Item1).Select(g => g.First()).ToList();
    }

    /// <summary>星期行可能写「二」，也可能是设了「星期」显示格式的日期序号。</summary>
    private static string WeekdayText(object? cell)
    {
        if (AsDate(cell) is { } date) return Weekdays[(int)date.DayOfWeek];
        var t = Text(cell).Replace("星期", "").Replace("周", "");
        return Weekdays.Contains(t) ? t : "";
    }

    private static DateOnly? AsDate(object? cell) => cell switch
    {
        DateTime dt => DateOnly.FromDateTime(dt),
        double d when d is > 40000 and < 60000 => DateOnly.FromDateTime(DateTime.FromOADate(d)),
        string s when s.Length >= 10 && DateTime.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) => DateOnly.FromDateTime(dt),
        _ => null
    };

    /// <summary>合计列里一格假别小时：空格为 0，读不成数字为 null。</summary>
    public static decimal? LeaveHours(string text)
        => text.Length == 0 ? 0m : decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var h) ? h : null;

    private static int IndexOf(IReadOnlyList<object?> row, string text)
    {
        for (var i = 0; i < row.Count; i++) if (Text(row[i]) == text) return i;
        return -1;
    }

    private static object? At(IReadOnlyList<object?> row, int i) => i >= 0 && i < row.Count ? row[i] : null;

    private static string Normalize(string s) => new(s.Where(ch => !char.IsWhiteSpace(ch)).ToArray());

    public static string Text(object? cell) => cell switch
    {
        null => "",
        string s => s.Trim(),
        double d => ((decimal)d).ToString(CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture).Trim(),
        _ => cell.ToString()?.Trim() ?? ""
    };
}
