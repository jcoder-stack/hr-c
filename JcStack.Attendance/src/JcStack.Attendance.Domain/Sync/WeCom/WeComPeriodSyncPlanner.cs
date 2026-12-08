using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Sync;

/// <summary>整周期同步选出的人：<paramref name="Covered"/> 走接口，<paramref name="NeedsFile"/> 只能靠文件导入。</summary>
public sealed record PeriodSyncPeople(IReadOnlyList<(Employee Employee, string Account)> Covered, IReadOnlyList<Employee> NeedsFile);

public static class WeComPeriodSyncPlanner
{
    /// <summary>
    /// 挡住时返回第一个命中的原因、范围为空；否则范围是周期，起点不早于开始同步日期，终点不晚于今天。
    /// 不要求当月花名册：同步的是当前在职的人，花名册导入后再更新入职与离职。
    /// </summary>
    public static (PeriodSyncBlock Block, DateOnly? From, DateOnly? To) Evaluate(bool configured, DateOnly? syncFrom, DateOnly periodFrom, DateOnly periodTo,
        bool periodClosed, DateOnly today)
    {
        if (!configured || syncFrom is not { } start) return Blocked(PeriodSyncBlock.NotConfigured);
        if (periodClosed) return Blocked(PeriodSyncBlock.PeriodClosed);
        if (periodTo < start) return Blocked(PeriodSyncBlock.BeforeSyncFrom);
        if (periodFrom > today) return Blocked(PeriodSyncBlock.PeriodNotStarted);

        var from = periodFrom > start ? periodFrom : start;
        var to = periodTo < today ? periodTo : today;
        // 周期已开始而开始同步日期还没到
        if (from > to) return Blocked(PeriodSyncBlock.BeforeSyncFrom);

        return (PeriodSyncBlock.None, from, to);
    }

    /// <summary>
    /// 范围内在职的人按账号分流：绑了账号的走接口，不管通讯录里有没有；已发现账号不在企微的靠文件。未绑定而通讯录有同名者两边都不进：同名可能是同一个人，由「对不上花名册」处理，
    /// 不在这里替人决定是否导入文件。
    /// </summary>
    public static PeriodSyncPeople SelectPeople(IReadOnlyList<Employee> employees, IReadOnlyList<WeComMember> members, DateOnly from, DateOnly to)
    {
        var memberNames = members
            .Select(m => PersonName.Normalize(m.Name, ""))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var covered = new List<(Employee, string)>();
        var needsFile = new List<Employee>();
        foreach (var employee in employees.Where(e => e.IsEmployedDuring(from, to)))
        {
            var account = employee.FindExternalId(ExternalIdProvider.WeCom);
            if (!string.IsNullOrEmpty(account))
            {
                if (employee.WeComGoneOn == null) covered.Add((employee, account));
                else needsFile.Add(employee);
            }
            else if (!memberNames.Contains(PersonName.Normalize(employee.Name, "") ?? employee.Name))
            {
                needsFile.Add(employee);
            }
        }
        return new PeriodSyncPeople(covered, needsFile);
    }

    private static (PeriodSyncBlock, DateOnly?, DateOnly?) Blocked(PeriodSyncBlock block) => (block, null, null);
}
