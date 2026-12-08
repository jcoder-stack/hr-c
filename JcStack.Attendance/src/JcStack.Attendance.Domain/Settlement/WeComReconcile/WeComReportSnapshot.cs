using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace JcStack.Attendance.Settlement.WeComReconcile;

/// <summary>企微月报读出内容的存取：每格只存原样文字，读回时再解析，存和比用同一套口径。</summary>
public static class WeComReportSnapshot
{
    private sealed record ReportData(List<string> Columns, List<string> NotCompared, List<string> Unknown, List<PersonData> People);
    private sealed record PersonData(string Account, string? Name, string? Department, Dictionary<string, string> Cells);

    public static string Serialize(WeComMonthlyReport report)
        => JsonSerializer.Serialize(new ReportData(report.Columns.Select(c => c.Key).ToList(), report.NotComparedColumns.ToList(), report.UnknownColumns.ToList(),
            report.People.Select(p => new PersonData(p.Account, p.Name, p.Department, p.Cells.ToDictionary(c => c.Key, c => c.Value.Text))).ToList()));

    public static WeComMonthlyReport Deserialize(string json)
    {
        var data = JsonSerializer.Deserialize<ReportData>(json)!;
        return new WeComMonthlyReport(
            data.Columns.Select(k => WeComReportColumns.Find(k)).Where(c => c != null).Select(c => c!).ToList(),
            data.NotCompared, data.Unknown,
            data.People.Select(p => new WeComReportPerson(p.Account, p.Name, p.Department, p.Cells.ToDictionary(c => c.Key, c => WeComReportCell.Parse(c.Value)))).ToList());
    }
}
