using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Volo.Abp;

namespace JcStack.Attendance.Settlement.WeComReconcile;

/// <summary>企微月报的一格：原样文字回显给 HR 回原表核对；空格与 <c>--</c> 为空。</summary>
public sealed record WeComReportCell(string Text, decimal? Value, int Decimals)
{
    public bool IsEmpty => Text.Length == 0;
    public bool IsNumber => IsEmpty || Value.HasValue;

    public static WeComReportCell Parse(string? raw)
    {
        var text = raw?.Trim() ?? "";
        if (text is "" or "--") return new WeComReportCell("", null, 0);
        if (!decimal.TryParse(text.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            return new WeComReportCell(text, null, 0);
        var dot = text.IndexOf('.');
        return new WeComReportCell(text, value, dot < 0 ? 0 : text.Length - dot - 1);
    }
}

public sealed record WeComReportPerson(string Account, string? Name, string? Department, IReadOnlyDictionary<string, WeComReportCell> Cells);

/// <summary>读出的企微月报：会比的列按表里的顺序；认得但不比的列、认不出的列只计列名。</summary>
public sealed record WeComMonthlyReport(
    IReadOnlyList<WeComReportColumn> Columns,
    IReadOnlyList<string> NotComparedColumns,
    IReadOnlyList<string> UnknownColumns,
    IReadOnlyList<WeComReportPerson> People)
{
    /// <summary>每列的比对精度 = max(企微这一列显示格式的小数位, 整列非空格子里最多的小数位)：
    /// 按格取会让「1」这样恰好是整数的格子把半天的差异抹掉。</summary>
    public int PrecisionOf(WeComReportColumn column)
        => People.Select(p => p.Cells.GetValueOrDefault(column.Key)).Where(c => c is { IsEmpty: false, Value: not null })
            .Select(c => c!.Decimals).Append(column.DisplayDecimals).Max();
}

public static class WeComMonthlyReportParser
{
    /// <summary>标题行在表头之前，最多往下找这么多行就放弃（技术上限）。</summary>
    private const int HeaderSearchRows = 10;

    /// <summary>按行读出的表格（行内按列位置）解析成月报；读不了时抛 <see cref="AttendanceErrorCodes.WeComReportInvalid"/>，Reason 给 HR 看。</summary>
    public static WeComMonthlyReport Parse(IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        var top = -1;
        for (var i = 0; i < Math.Min(rows.Count, HeaderSearchRows) && top < 0; i++)
            if (rows[i].Any(c => c != null && WeComReportColumns.IsAccount(WeComReportColumns.BaseKey(c)))) top = i;
        if (top < 0) throw Invalid("没有找到「账号」列，这不像企微导出的月报");

        // 企微月报的表头分两行：上一行是姓名 / 账号 / 所属规则与各组名，下一行才是具体指标
        var header = rows[top].Select(c => c?.Trim() ?? "").ToList();
        var firstData = top + 1;
        if (firstData < rows.Count && CountMetrics(rows[firstData]) > CountMetrics(rows[top]))
        {
            var lower = rows[firstData];
            var width = Math.Max(header.Count, lower.Count);
            header = Enumerable.Range(0, width).Select(i =>
            {
                var below = i < lower.Count ? lower[i]?.Trim() : null;
                if (!string.IsNullOrEmpty(below)) return below;
                var above = i < header.Count ? header[i] : "";
                return WeComReportColumns.IsIdentity(WeComReportColumns.BaseKey(above)) ? above : "";
            }).ToList();
            firstData++;
        }

        var columns = new List<WeComReportColumn>();
        var notCompared = new List<string>();
        var unknown = new List<string>();
        var positions = new Dictionary<string, int>();
        int? account = null, name = null, department = null;
        for (var i = 0; i < header.Count; i++)
        {
            if (header[i].Length == 0) continue;
            var key = WeComReportColumns.BaseKey(header[i]);
            if (WeComReportColumns.IsAccount(key)) account ??= i;
            else if (key == WeComReportColumns.NameHeader) name ??= i;
            else if (key is WeComReportColumns.DepartmentHeader or "所在部门") department ??= i;
            else if (WeComReportColumns.IsIdentity(key)) continue;
            else if (WeComReportColumns.Find(key) is { } column)
            {
                if (positions.TryAdd(key, i)) columns.Add(column);
            }
            else if (WeComReportColumns.IsNotCompared(key)) notCompared.Add(header[i].Replace('\n', ' '));
            else unknown.Add(header[i]);
        }
        if (columns.Count == 0) throw Invalid("表里没有认得出的企微考勤列（如应出勤天数、迟到次数），这不像企微导出的月报");

        var people = new List<WeComReportPerson>();
        foreach (var row in rows.Skip(firstData))
        {
            var acc = At(row, account);
            if (string.IsNullOrEmpty(acc)) continue;
            people.Add(new WeComReportPerson(acc, NullIfEmpty(At(row, name)), NullIfEmpty(At(row, department)),
                positions.ToDictionary(p => p.Key, p => WeComReportCell.Parse(At(row, p.Value)))));
        }
        if (people.Count == 0) throw Invalid("没有读到任何人：账号列下面是空的");

        var duplicated = people.GroupBy(p => p.Account, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicated.Count > 0) throw Invalid($"月报里账号重复：{string.Join("、", duplicated)}，请处理重复行后重新上传");

        return new WeComMonthlyReport(columns, notCompared, unknown, people);
    }

    private static int CountMetrics(IReadOnlyList<string?> row)
        => row.Count(c => !string.IsNullOrWhiteSpace(c) && WeComReportColumns.BaseKey(c!) is var k
                          && (WeComReportColumns.Find(k) != null || WeComReportColumns.IsNotCompared(k)));

    private static string? At(IReadOnlyList<string?> row, int? index) => index is { } i && i < row.Count ? row[i]?.Trim() : null;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static BusinessException Invalid(string reason)
        => new BusinessException(AttendanceErrorCodes.WeComReportInvalid).WithData("Reason", reason);
}
