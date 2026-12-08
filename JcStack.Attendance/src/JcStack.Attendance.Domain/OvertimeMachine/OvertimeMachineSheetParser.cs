using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Volo.Abp;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>把加班机刷卡表的文本网格认成「人 + 日期 + 时刻」的刷卡清单；认不出的一律整份拒绝，不猜。</summary>
public static class OvertimeMachineSheetParser
{
    private static readonly Regex RangePattern = new(@"考勤日期[：:]\s*(\d{4}-\d{2}-\d{2})\s*[～~〜]\s*(\d{4}-\d{2}-\d{2})", RegexOptions.Compiled);
    private static readonly Regex TimePattern = new(@"^(\d{1,2}):(\d{2})$", RegexOptions.Compiled);

    public static OvertimeMachineSheet Parse(IReadOnlyList<IReadOnlyList<string?>> grid)
    {
        var (from, to) = ReadRange(grid);
        var cards = new List<OvertimeMachineCard>();
        var persons = 0;

        for (var r = 0; r < grid.Count; r++)
        {
            if (FindValue(grid[r], "工号") is not { } no) continue;
            persons++;
            var name = FindValue(grid[r], "姓名");
            if (name == null || FindValue(grid[r], "部门") == null)
                throw Invalid(r, "缺少姓名或部门");
            no = no.Trim();
            name = name.Trim();

            var dayRow = r + 1;
            var dayByColumn = ReadDays(grid, dayRow, from, to);
            for (var p = dayRow + 1; p < grid.Count && FindValue(grid[p], "工号") == null; p++)
            {
                var dayColumns = dayByColumn.Select(d => d.Column).ToHashSet();
                for (var c = 0; c < grid[p].Count; c++)
                    if (!dayColumns.Contains(c) && !string.IsNullOrWhiteSpace(grid[p][c]))
                        throw Invalid(p, $"第 {c + 1} 列有内容但这一列没有日号：{grid[p][c]!.Trim()}");
                foreach (var (col, day) in dayByColumn)
                {
                    var text = col < grid[p].Count ? grid[p][col] : null;
                    foreach (var minute in ReadMinutes(text, p, col))
                    {
                        if (name.Length == 0) throw Invalid(r, $"工号 {no} 有刷卡但没有姓名");
                        cards.Add(new OvertimeMachineCard(no, name, day, minute));
                    }
                }
            }
        }

        if (persons == 0)
            throw new BusinessException(AttendanceErrorCodes.OvertimeMachineSheetInvalid).WithData("Reason", "没有找到人员");

        return new OvertimeMachineSheet(from, to, persons, cards);
    }

    private static (DateOnly From, DateOnly To) ReadRange(IReadOnlyList<IReadOnlyList<string?>> grid)
    {
        for (var r = 0; r < grid.Count; r++)
            for (var c = 0; c < grid[r].Count; c++)
            {
                var m = grid[r][c] is { } text ? RangePattern.Match(text) : Match.Empty;
                if (!m.Success) continue;
                if (!DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
                    || !DateOnly.TryParseExact(m.Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to)
                    || to < from)
                    throw Invalid(r, "考勤日期区间不对");
                if (from.Year != to.Year || from.Month != to.Month)
                    throw Invalid(r, "考勤日期区间跨月，日号对不上日期");
                return (from, to);
            }
        throw new BusinessException(AttendanceErrorCodes.OvertimeMachineSheetInvalid).WithData("Reason", "找不到「考勤日期」");
    }

    private static List<(int Column, DateOnly Date)> ReadDays(IReadOnlyList<IReadOnlyList<string?>> grid, int row, DateOnly from, DateOnly to)
    {
        var days = new List<(int, DateOnly)>();
        var seen = new HashSet<int>();
        if (row < grid.Count)
            for (var c = 0; c < grid[row].Count; c++)
            {
                var text = grid[row][c]?.Trim();
                if (string.IsNullOrEmpty(text)) continue;
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var day))
                    throw Invalid(row, $"日号行第 {c + 1} 列不是数字：{text}");
                if (day < from.Day || day > to.Day)
                    throw Invalid(row, $"日号 {day} 不在考勤日期区间内");
                if (!seen.Add(day))
                    throw Invalid(row, $"日号 {day} 重复");
                days.Add((c, new DateOnly(from.Year, from.Month, day)));
            }
        if (days.Count == 0) throw Invalid(Math.Min(row, grid.Count - 1), "工号行下面没有日号行");
        return days;
    }

    private static IEnumerable<int> ReadMinutes(string? text, int row, int col)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        foreach (var token in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0))
        {
            var m = TimePattern.Match(token);
            if (!m.Success || int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) > 23 || int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) > 59)
                throw Invalid(row, $"第 {col + 1} 列的刷卡时间读不了：{token}");
            yield return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>标签格（如「工号：」）后一格的值；该行没有这个标签返回 null，标签后无值返回空串。</summary>
    private static string? FindValue(IReadOnlyList<string?> row, string label)
    {
        for (var c = 0; c < row.Count; c++)
        {
            var text = row[c]?.Trim();
            if (text is not (null or "") && text.TrimEnd('：', ':').Trim() == label && text.Length <= label.Length + 1)
                return c + 1 < row.Count ? row[c + 1] ?? "" : "";
        }
        return null;
    }

    private static BusinessException Invalid(int zeroBasedRow, string reason) =>
        new BusinessException(AttendanceErrorCodes.OvertimeMachineSheetInvalid).WithData("Reason", $"第{zeroBasedRow + 1}行：{reason}");
}
