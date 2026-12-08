using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

/// <summary>花名册在职却不在企微通讯录里的人；以及通讯录里有、却对不上花名册的账号（Employee 为空表示没绑任何员工）。</summary>
public sealed record WeComRosterDiff(IReadOnlyList<Employee> RosterActiveNotInContacts, IReadOnlyList<(string Account, Employee? Employee)> ContactNotOnRoster);

/// <summary>通讯录与花名册的差异只提示不拦截：同步照常进行，HR 在周期巡检里核对。</summary>
public static class WeComRosterComparison
{
    /// <summary>员工须连同账号一起加载。周期末尚未到来时，在职与否按今天判断，以免把未发生的离职算进去。</summary>
    public static WeComRosterDiff Compare(IReadOnlyList<Employee> employees, IReadOnlyList<WeComMemberPresence> presences,
        IReadOnlySet<string> ignoredAccounts, DateOnly periodFrom, DateOnly periodTo, DateOnly today, TimeZoneInfo tz)
    {
        var judgeDay = periodTo < today ? periodTo : today;
        // 周期末之后才不见的账号，在周期末仍在通讯录里
        var inContacts = presences
            .Where(p => p.MissingSinceUtc is not { } missing || LocalTime.ToLocalDate(missing, tz) > periodTo)
            .Select(p => p.Account)
            .ToHashSet(StringComparer.Ordinal);

        var rosterActive = employees
            .Where(e => e.IsEmployedDuring(periodFrom, periodTo) && e.IsActiveOn(judgeDay))
            .Where(e => e.FindExternalId(ExternalIdProvider.WeCom) is not { } account || !inContacts.Contains(account))
            .ToList();

        var employeeByAccount = new Dictionary<string, Employee>(StringComparer.Ordinal);
        foreach (var e in employees)
            if (e.FindExternalId(ExternalIdProvider.WeCom) is { } account) employeeByAccount.TryAdd(account, e);

        var contactsOffRoster = new List<(string Account, Employee? Employee)>();
        foreach (var account in inContacts.OrderBy(a => a, StringComparer.Ordinal))
        {
            if (!employeeByAccount.TryGetValue(account, out var employee))
            {
                if (!ignoredAccounts.Contains(account)) contactsOffRoster.Add((account, null));
            }
            else if (employee.LeaveDate is { } leave && leave <= periodTo)
            {
                contactsOffRoster.Add((account, employee));
            }
        }

        return new WeComRosterDiff(rosterActive, contactsOffRoster);
    }
}
