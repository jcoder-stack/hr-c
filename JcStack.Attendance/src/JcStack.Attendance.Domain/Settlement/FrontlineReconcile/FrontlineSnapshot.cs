using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace JcStack.Attendance.Settlement.FrontlineReconcile;

/// <summary>一份上传文件里读出的一张表。</summary>
public sealed record FrontlineUpload(string FileName, FrontlineSheet Sheet);

/// <summary>文员表读出内容的存取：每格只存原样文字，读回时用同一个解析器再解析一遍，存和比不会是两套口径。</summary>
public static class FrontlineSnapshot
{
    private sealed record SheetData(string FileName, string SheetName, string Title, string? Month, string? Problem, string? Note, List<PersonData> People,
        List<string>? BlockTitles = null, List<string>? Columns = null);
    private sealed record PersonData(string Name, Dictionary<string, string> Days, Dictionary<string, decimal> Overtime, Dictionary<string, string> Leaves, int Block = 0);

    public static string Serialize(IEnumerable<FrontlineUpload> uploads)
        => JsonSerializer.Serialize(uploads.Select(u => new SheetData(u.FileName, u.Sheet.SheetName, u.Sheet.Title, u.Sheet.Month?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            u.Sheet.Problem, u.Sheet.Note,
            u.Sheet.People.Select(p => new PersonData(p.Name,
                p.Days.ToDictionary(d => Key(d.Key), d => d.Value.Text),
                (p.Overtime ?? new Dictionary<DateOnly, decimal>()).ToDictionary(d => Key(d.Key), d => d.Value),
                p.Leaves.ToDictionary(l => l.Key, l => l.Value.Text), p.Block)).ToList(),
            u.Sheet.BlockTitles?.ToList(), u.Sheet.Columns?.ToList())).ToList());

    public static List<FrontlineUpload> Deserialize(string json)
        => (JsonSerializer.Deserialize<List<SheetData>>(json) ?? new List<SheetData>()).Select(s => new FrontlineUpload(s.FileName,
            new FrontlineSheet(s.SheetName, s.Title, s.Month == null ? null : DateOnly.ParseExact(s.Month, "yyyy-MM-dd", CultureInfo.InvariantCulture), s.Problem,
                s.People.Select(p => new FrontlinePerson(p.Name,
                    p.Days.ToDictionary(d => Date(d.Key), d => FrontlineCell.Parse(d.Value)),
                    p.Leaves.ToDictionary(l => l.Key, l => (l.Value, FrontlineSheetParser.LeaveHours(l.Value))),
                    p.Overtime.ToDictionary(o => Date(o.Key), o => o.Value), p.Block)).ToList(),
                s.Note, s.BlockTitles, s.Columns))).ToList();

    private static string Key(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly Date(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
