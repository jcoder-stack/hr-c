using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

/// <summary>打卡 / 审批导入按企微账号找已建档员工；员工只由在职花名册建立，这里不建人、不改姓名部门。</summary>
public class EmployeeDirectorySync : DomainService
{
    private readonly IEmployeeRepository _employees;

    public EmployeeDirectorySync(IEmployeeRepository employees) => _employees = employees;

    public virtual async Task<DirectoryLookupResult> LookupAsync(IReadOnlyCollection<DirectoryEntry> entries, bool dryRun)
    {
        var byAccount = new Dictionary<string, DirectoryEntry>(StringComparer.Ordinal);
        foreach (var e in entries) byAccount[e.Account] = e;

        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var snapshotted = new List<Employee>();
        foreach (var employee in await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, byAccount.Keys.ToList()))
            foreach (var ext in employee.ExternalIds.Where(x => x.Provider == ExternalIdProvider.WeCom && byAccount.ContainsKey(x.Value)))
            {
                ids[ext.Value] = employee.Id;
                var entry = byAccount[ext.Value];
                // 企微规则名与班次文本是考勤数据，「规则名对不上」巡检靠它们，照常更新
                if (!dryRun && (entry.ExternalGroupName != null || entry.ExternalShiftText != null))
                {
                    employee.SetExternalSnapshot(entry.ExternalGroupName ?? employee.ExternalGroupName, entry.ExternalShiftText ?? employee.ExternalShiftText);
                    snapshotted.Add(employee);
                }
            }

        if (snapshotted.Count > 0) await _employees.UpdateManyAsync(snapshotted);
        var unknown = byAccount.Keys.Where(a => !ids.ContainsKey(a)).Order(StringComparer.Ordinal).ToList();
        return new DirectoryLookupResult(ids, unknown);
    }
}
