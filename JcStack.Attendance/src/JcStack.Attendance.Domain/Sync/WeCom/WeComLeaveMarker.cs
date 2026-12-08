using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Sync;

/// <summary>按企微账号是否还在，标记推断离职或撤销它，并请求重排与重算。</summary>
public class WeComLeaveMarker : DomainService
{
    private readonly IEmployeeRepository _employees;
    private readonly EmploymentChangeRescheduler _rescheduler;

    public WeComLeaveMarker(IEmployeeRepository employees, EmploymentChangeRescheduler rescheduler)
    {
        _employees = employees; _rescheduler = rescheduler;
    }

    /// <summary>
    /// 账号已不在企微的人标为推断离职，日期记发现当天：之前没打卡的日子照常判旷工，HR 才看得到有人离职、去更新花名册。
    /// </summary>
    public virtual async Task<IReadOnlyList<Employee>> MarkAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly today)
    {
        if (employeeIds.Count == 0) return Array.Empty<Employee>();
        var employees = (await _employees.GetListByIdsAsync(employeeIds, includeDetails: true))
            .Where(e => e.Status == EmployeeStatus.Active && e.LeaveDate == null).ToList();
        var changes = employees.Select(employee => EmploymentChange.Capture(employee, e => e.TerminateByWeCom(today, today))).ToList();
        await _employees.UpdateManyAsync(employees);
        await _rescheduler.RequestAsync(changes);
        return employees;
    }

    /// <summary>打卡接口又查得到账号的人：撤销推断的离职。返回被撤销的人与原推断日期。</summary>
    public virtual async Task<IReadOnlyList<(Employee Employee, DateOnly InferredDate)>> RestoreAsync(IReadOnlyCollection<string> accounts)
    {
        var known = (await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, accounts, includeDetails: true))
            .Where(e => e.WeComGoneOn != null).ToList();
        var changes = new List<EmploymentChange>();
        var restored = new List<(Employee, DateOnly)>();
        foreach (var employee in known)
        {
            var inferred = employee.LeaveDate;
            var reopened = false;
            var change = EmploymentChange.Capture(employee, e => reopened = e.SeenInWeCom());
            if (!reopened) continue;
            changes.Add(change);
            restored.Add((employee, inferred!.Value));
        }
        if (known.Count > 0) await _employees.UpdateManyAsync(known);
        await _rescheduler.RequestAsync(changes);
        return restored;
    }
}
