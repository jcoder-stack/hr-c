using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Settlement.FrontlineReconcile;

namespace JcStack.Attendance.Settlement;

/// <summary>本周期在用的一张文员表。</summary>
public sealed record ClerkTable(string FileName, FrontlineSheet Sheet)
{
    public string FileKey => DepartmentSheetSource.KeyOf(FileName);
}

/// <summary>一张文员表的归并去向：<paramref name="Sheet"/> 为空即未归并，单独成表。<paramref name="Inherited"/> 表示沿用的是更早周期的指定。</summary>
public sealed record ClerkTablePlacement(ClerkTable Table, DepartmentSheet? Sheet, string? BlockTitle, int SortOrder, bool Inherited);

/// <summary>导出的一块：标题与按文员表行序排的人名。</summary>
public sealed record DepartmentSheetBlock(string Title, IReadOnlyList<string> Names);

/// <summary>导出的一张表。<paramref name="Merged"/> 为假表示它来自没有归并的文员表。</summary>
public sealed record DepartmentSheetPlan(string Name, string Title, bool Merged, IReadOnlyList<DepartmentSheetBlock> Blocks, IReadOnlyList<string> Columns);

/// <summary>文员表 + 归并指定 → 导出哪几张表、每张几块、每块有谁。只取文员表的结构，不取里面的数。</summary>
public static class DepartmentSheetLayout
{
    /// <summary>本周期参与对账的文员表（月份对得上、有人的）。</summary>
    public static List<ClerkTable> Tables(IEnumerable<FrontlineSheetFile> files, DateOnly month)
        => files.SelectMany(f => f.Sheets.Where(s => FrontlineSheetFiles.SkipReason(s, month) == null).Select(s => new ClerkTable(f.FileName, s))).ToList();

    /// <summary>每张文员表取本周期的指定；没有时沿用更早周期里最近的一条。指向的部门考勤表已删掉的当作未归并。</summary>
    public static List<ClerkTablePlacement> Place(IEnumerable<ClerkTable> tables, string periodCode, IEnumerable<DepartmentSheetSource> sources, IEnumerable<DepartmentSheet> sheets)
    {
        var byId = sheets.ToDictionary(s => s.Id);
        var latest = sources.Where(s => string.CompareOrdinal(s.PeriodCode, periodCode) <= 0)
            .GroupBy(s => (s.FileKey, s.SheetName))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.PeriodCode, StringComparer.Ordinal).First());
        return tables.Select(t =>
        {
            var source = latest.GetValueOrDefault((t.FileKey, t.Sheet.SheetName));
            var sheet = source?.DepartmentSheetId is { } id ? byId.GetValueOrDefault(id) : null;
            return new ClerkTablePlacement(t, sheet, sheet == null ? null : source!.BlockTitle, sheet == null ? 0 : source!.SortOrder, source != null && source.PeriodCode != periodCode);
        }).ToList();
    }

    /// <summary>归并好的表按部门考勤表的顺序在前，没归并的文员表各自成表在后。<paramref name="monthTitle"/> 是标题里的「2026年10月」。</summary>
    public static List<DepartmentSheetPlan> Plan(IReadOnlyList<ClerkTablePlacement> placements, string monthTitle)
    {
        var plans = new List<DepartmentSheetPlan>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in placements.Where(p => p.Sheet != null).GroupBy(p => p.Sheet!).OrderBy(g => g.Key.SortOrder).ThenBy(g => g.Key.Name, StringComparer.Ordinal))
        {
            var parts = group.OrderBy(p => p.SortOrder).ThenBy(p => p.Table.FileName, StringComparer.Ordinal).ThenBy(p => p.Table.Sheet.SheetName, StringComparer.Ordinal).ToList();
            plans.Add(new DepartmentSheetPlan(Unique(names, group.Key.Name), monthTitle + group.Key.Title, true,
                parts.SelectMany(p => Blocks(p.Table.Sheet, p.BlockTitle)).ToList(), Columns(parts.Select(p => p.Table.Sheet))));
        }
        var loose = placements.Where(p => p.Sheet == null).ToList();
        var sheetsPerFile = loose.GroupBy(p => p.Table.FileName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var p in loose)
        {
            var file = System.IO.Path.GetFileNameWithoutExtension(p.Table.FileName);
            var name = sheetsPerFile[p.Table.FileName] == 1 ? file : $"{file}-{p.Table.Sheet.SheetName}";
            plans.Add(new DepartmentSheetPlan(Unique(names, DepartmentSheet.SafeName(name)), monthTitle + WithoutMonth(FirstLine(p.Table.Sheet)), false, Blocks(p.Table.Sheet, null),
                Columns(new[] { p.Table.Sheet })));
        }
        return plans;
    }

    /// <summary>文员表自己分了几块就展开成几块；<paramref name="title"/> 只替换第一块的标题。早先保存的内容没有记块标题，整张表当一块、用表的标题。</summary>
    private static List<DepartmentSheetBlock> Blocks(FrontlineSheet sheet, string? title)
        => sheet.People.GroupBy(p => p.Block).OrderBy(g => g.Key)
            .Select((g, i) => new DepartmentSheetBlock(
                i == 0 && title != null ? title : sheet.BlockTitles != null && g.Key < sheet.BlockTitles.Count && sheet.BlockTitles[g.Key].Length > 0 ? sheet.BlockTitles[g.Key] : FirstLine(sheet),
                g.Select(p => p.Name).ToList()))
            .ToList();

    /// <summary>早先保存的内容里标题是表头上方各行连在一起的，标记说明也在里面，只取它之前的部分。</summary>
    private static string FirstLine(FrontlineSheet sheet)
    {
        if (sheet.BlockTitles is { Count: > 0 } titles && titles[0].Length > 0) return titles[0];
        var legend = sheet.Title.IndexOf("标记", StringComparison.Ordinal);
        return (legend > 0 ? sheet.Title[..legend] : sheet.Title).Trim();
    }

    /// <summary>文员的标题常沿用上月的年月（标题写 9 月、表是 10 月的）：开头的年月去掉，统一换成周期的。</summary>
    private static string WithoutMonth(string title) => LeadingMonth.Replace(title, "");

    private static readonly System.Text.RegularExpressions.Regex LeadingMonth = new(@"^\s*20\d{2}\s*年\s*\d{1,2}\s*月份?\s*", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static List<string> Columns(IEnumerable<FrontlineSheet> sheets)
    {
        var present = sheets.SelectMany(s => s.Columns ?? Array.Empty<string>()).ToHashSet();
        return DepartmentSheetColumns.Optional.Where(present.Contains).ToList();
    }

    private static string Unique(HashSet<string> used, string name)
    {
        var candidate = name;
        for (var n = 2; !used.Add(candidate); n++)
        {
            var suffix = $"({n})";
            candidate = (name.Length + suffix.Length <= DepartmentSheet.MaxNameLength ? name : name[..(DepartmentSheet.MaxNameLength - suffix.Length)]) + suffix;
        }
        return candidate;
    }
}
