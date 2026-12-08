using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Settlement.FrontlineReconcile;

/// <summary>一份文员表文件读出的内容；<see cref="ImportBatchId"/> 为空的是对账页整体上传时代存下的旧内容。</summary>
public sealed record FrontlineSheetFile(string FileName, DateTime SavedAtUtc, Guid? SavedBy, Guid? ImportBatchId, IReadOnlyList<FrontlineSheet> Sheets);

/// <summary>因为同一个人在更晚导入的另一份文件里也有而没参与比对的一行。</summary>
public sealed record FrontlineSuperseded(string FileName, string SheetName, string PersonName, string ByFileName);

/// <summary>一个周期对账时用哪些文员表。</summary>
public static class FrontlineSheetFiles
{
    /// <summary>每个文件名取最近保存的那一份，同名的新批次整体替换旧的，别的文件保留；文件名不分大小写。</summary>
    public static List<FrontlineSheetFile> Effective(IEnumerable<FrontlineSheetFile> files)
        => files.GroupBy(f => f.FileName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(f => f.SavedAtUtc).ThenByDescending(f => f.ImportBatchId.HasValue).First())
            .OrderBy(f => f.FileName, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// 参与比对的人。同一个人（按姓名去空白）出现在几份不同文件里、较早导入那份记了内容的天在较晚导入那份里也都有内容时，
    /// 较早那份的这一行是旧稿，不参与比对；两份各记了对方没有的天（月中调部门，各记半个月）时两行都留。同一份文件里的各张表照旧都算。
    /// 同名文件的替换（<see cref="Effective"/>）管不到这种情况：两份文件名不同、内容有重叠的表会让同一个人被算两次。
    /// </summary>
    public static (List<(FrontlineSheetFile File, FrontlineSheet Sheet, FrontlinePerson Person)> Used, List<FrontlineSuperseded> Superseded) Resolve(
        IEnumerable<FrontlineSheetFile> files, DateOnly month)
    {
        var kept = new Dictionary<string, List<(string FileName, HashSet<DateOnly> Days)>>(StringComparer.Ordinal);
        var used = new List<(FrontlineSheetFile, FrontlineSheet, FrontlinePerson)>();
        var superseded = new List<FrontlineSuperseded>();
        foreach (var file in files.OrderByDescending(f => f.SavedAtUtc).ThenByDescending(f => f.ImportBatchId.HasValue).ThenBy(f => f.FileName, StringComparer.Ordinal))
            foreach (var sheet in file.Sheets.Where(sh => SkipReason(sh, month) == null))
                foreach (var person in sheet.People)
                {
                    var key = new string(person.Name.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
                    var days = RecordedDays(person);
                    var rows = kept.TryGetValue(key, out var existing) ? existing : kept[key] = new List<(string, HashSet<DateOnly>)>();
                    var newer = rows.FirstOrDefault(r => !string.Equals(r.FileName, file.FileName, StringComparison.OrdinalIgnoreCase) && days.IsSubsetOf(r.Days));
                    if (newer.FileName != null)
                    {
                        superseded.Add(new FrontlineSuperseded(file.FileName, sheet.SheetName, person.Name, newer.FileName));
                        continue;
                    }
                    rows.Add((file.FileName, days));
                    used.Add((file, sheet, person));
                }
        return (used, superseded);
    }

    public static List<(FrontlineSheetFile File, FrontlineSheet Sheet, FrontlinePerson Person)> UsedPeople(IEnumerable<FrontlineSheetFile> files, DateOnly month)
        => Resolve(files, month).Used;

    private static HashSet<DateOnly> RecordedDays(FrontlinePerson person)
        => person.Days.Where(d => d.Value.Hours != null || !string.IsNullOrWhiteSpace(d.Value.Text)).Select(d => d.Key)
            .Concat(person.Overtime?.Where(o => o.Value != 0).Select(o => o.Key) ?? Enumerable.Empty<DateOnly>()).ToHashSet();

    /// <summary>这张表为什么不用来比 <paramref name="month"/>；能用时为空。</summary>
    public static string? SkipReason(FrontlineSheet sheet, DateOnly month)
        => sheet.Problem ?? (sheet.Month == null ? "认不出是哪个月的表" : sheet.Month != month ? $"是 {sheet.Month:yyyy年M月} 的表" : sheet.People.Count == 0 ? "表里没有人" : null);

    /// <summary>
    /// 一份文员表文件按哪个月导入：锁定了月份就用它（没有该月可用表时由导入器按月份拒绝）；
    /// 没锁定时用可用表写的月份，可用表跨几个月或一张可用的都没有时给出失败原因。
    /// </summary>
    public static (DateOnly? Month, string? Failure) ChooseMonth(IReadOnlyList<FrontlineSheet> sheets, DateOnly? lockedMonth)
    {
        if (lockedMonth != null) return (lockedMonth, null);
        var months = sheets.Where(s => s.Month is { } m && SkipReason(s, m) == null).Select(s => s.Month!.Value).Distinct().ToList();
        if (months.Count == 1) return (months[0], null);
        if (months.Count > 1) return (null, "一个文件里有几个月的表，请分开导入");
        var why = sheets.Count == 0 ? "文件里没有工作表" : string.Join("；", sheets.Select(s => $"{s.SheetName}：{SkipReason(s, s.Month ?? default)}"));
        return (null, $"文件里没有可用的文员表（{why}）");
    }

    /// <summary>一行保存的内容拆成文件：导入批次一行一份文件；旧的整体上传一行里有几份就拆几份，各自参与同名替换。</summary>
    public static IEnumerable<FrontlineSheetFile> Of(ReconcileSnapshot snapshot)
        => FrontlineSnapshot.Deserialize(snapshot.Payload)
            .GroupBy(u => u.FileName, StringComparer.Ordinal)
            .Select(g => new FrontlineSheetFile(g.Key, snapshot.SavedAtUtc, snapshot.SavedBy, snapshot.ImportBatchId, g.Select(u => u.Sheet).ToList()));
}
