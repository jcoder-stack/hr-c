using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Sync;

/// <summary>哪些人要单独查打卡接口、哪些人按离职处理。离职日期最终以花名册为准。</summary>
public static class WeComLeftPlanner
{
    /// <summary>
    /// 分批查询里一行都没返回的人：账号已删除的会被企微悄悄略过，只有单独查才知道。
    /// 已离职的也查，账号没了的人不参加接口卡对账；已发现账号不在的人另行单查，不在此列。
    /// </summary>
    public static IReadOnlyList<Employee> ToProbe(IReadOnlyList<Employee> employees, IReadOnlySet<string> returnedAccounts)
        => employees
            .Where(e => e.WeComGoneOn == null)
            .Where(e => e.FindExternalId(ExternalIdProvider.WeCom) is { Length: > 0 } account && !returnedAccounts.Contains(account))
            .ToList();

    /// <summary>账号已不在、还在职的人。已标过、又被花名册或 HR 认定仍在职的人不再标。</summary>
    public static IReadOnlyList<Employee> ToMark(IReadOnlyList<Employee> employees, IReadOnlySet<string> goneAccounts, DateOnly today)
        => employees
            .Where(e => e.Status == EmployeeStatus.Active && e.LeaveDate == null && e.WeComGoneOn == null && !(e.HireDate > today))
            .Where(e => e.FindExternalId(ExternalIdProvider.WeCom) is { Length: > 0 } account && goneAccounts.Contains(account))
            .ToList();
}
