using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import;

public sealed record SuspectedRehire(string Account, DateOnly LeaveDate, DateOnly LastPunchDate);

/// <summary>打卡导出里企微把离职人员的姓名标成「（已离职）」。没带这个标记、还在打卡的人，系统却登记为离职，
/// 又仍在最近一次花名册里、入职日期判断不出返聘时，很可能是返聘了或离职登记错了。只找出来提示，不改员工状态。</summary>
public static class SuspectedRehireDetector
{
    private static readonly string[] LeftMarks = { "（已离职）", "(已离职)" };

    public static IReadOnlyList<SuspectedRehire> Find(IReadOnlyList<PunchRow> rows, IReadOnlyDictionary<string, Employee> employeesByAccount, DateOnly? latestRosterSeenOn)
    {
        if (latestRosterSeenOn is not { } latest) return Array.Empty<SuspectedRehire>();
        var result = new List<SuspectedRehire>();
        foreach (var group in rows.GroupBy(r => r.Account, StringComparer.Ordinal))
        {
            if (group.Any(r => LeftMarks.Any(mark => r.Name.Contains(mark, StringComparison.Ordinal)))) continue;
            var punched = group.Where(r => r.HasPunch).ToList();
            if (punched.Count == 0) continue;
            if (!employeesByAccount.TryGetValue(group.Key, out var employee)) continue;
            if (employee.Status != EmployeeStatus.Left || employee.LeaveDate is not { } leave) continue;
            if (employee.RosterSeenOn != latest) continue;
            if (employee.HireDate is { } hire && hire > leave) continue;
            result.Add(new SuspectedRehire(group.Key, leave, punched.Max(r => r.Date)));
        }
        return result.OrderBy(r => r.Account, StringComparer.Ordinal).ToList();
    }
}
