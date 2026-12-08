using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Content;
using Volo.Abp.Validation;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Export)]
public class PeriodExportAppService : AttendanceAppService, IPeriodExportAppService
{
    private readonly PeriodManager _manager;
    private readonly PeriodExporter _exporter;
    private readonly PeriodEmployeeScope _scope;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeRepository _employees;
    private readonly IssueQueryFactory _issueQueries;

    public PeriodExportAppService(PeriodManager manager, PeriodExporter exporter, PeriodEmployeeScope scope, IDepartmentRepository departments, IAttendanceGroupRepository groups, IEmployeeRepository employees,
        IssueQueryFactory issueQueries)
    {
        _manager = manager; _exporter = exporter; _scope = scope; _departments = departments; _groups = groups; _employees = employees; _issueQueries = issueQueries;
    }

    public virtual async Task<IRemoteStreamContent> ExportAsync(string code, GetPeriodExportInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var employeeIds = await _scope.ResolveByGroupsAsync(period, input.DepartmentIds, input.IncludeSubDepartments, GroupIdsOf(input));
        var employee = input.EmployeeId.HasValue ? await _employees.GetAsync(input.EmployeeId.Value, includeDetails: true) : null;
        if (employee != null) employeeIds = employeeIds == null ? new List<Guid> { employee.Id } : employeeIds.Where(id => id == employee.Id).ToList();
        var account = employee?.ExternalIds.FirstOrDefault(x => x.Provider == ExternalIdProvider.WeCom)?.Value;
        switch (input.Format?.ToLowerInvariant())
        {
            case "xlsx":
                return new RemoteStreamContent(await _exporter.WriteXlsxAsync(period, employeeIds, await DescribeScopeAsync(period, input, employee, account), personal: employee != null), await _exporter.BuildFileNameAsync(period, "xlsx", account), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            case "csv":
            {
                var (headers, rows) = await _exporter.BuildSummaryRowsAsync(period, employeeIds);
                return new RemoteStreamContent(new MemoryStream(CsvWriter.Write(headers, rows)), await _exporter.BuildFileNameAsync(period, "csv", account), "text/csv");
            }
            default:
                throw new AbpValidationException(new List<ValidationResult> { new("format 只支持 xlsx 或 csv", new[] { nameof(GetPeriodExportInput.Format) }) });
        }
    }

    private static List<Guid> GroupIdsOf(GetPeriodExportInput input)
        => (input.AttendanceGroupId.HasValue ? input.AttendanceGroupIds.Append(input.AttendanceGroupId.Value) : input.AttendanceGroupIds).Distinct().ToList();

    /// <summary>筛选条件的可读描述；两个筛选都没给时为 null。组名与月报一致，取周期末那天的那一版。</summary>
    private async Task<string?> DescribeScopeAsync(AttendancePeriod period, GetPeriodExportInput input, Employee? employee, string? account)
    {
        var parts = new List<string>();
        if (employee != null) parts.Add($"员工：{employee.Name}{(account == null ? "" : $"（{account}）")}");
        if (input.DepartmentIds is { Count: > 0 })
        {
            var names = (await _departments.GetListAsync()).Where(d => input.DepartmentIds.Contains(d.Id)).Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal);
            parts.Add($"部门：{string.Join("、", names)}{(input.IncludeSubDepartments ? "（含下级）" : "（不含下级）")}");
        }
        var groupIds = GroupIdsOf(input);
        if (groupIds.Count > 0)
        {
            var names = (await _groups.GetListByIdsAsync(groupIds)).ToDictionary(g => g.Id, g => g.AsOf(period.DateTo).Name);
            parts.Add($"考勤组：{string.Join("、", groupIds.Select(id => names.GetValueOrDefault(id) ?? id.ToString()).OrderBy(n => n, StringComparer.Ordinal))}");
        }
        return parts.Count == 0 ? null : string.Join("；", parts);
    }

    public virtual async Task<IRemoteStreamContent> ExportIssuesAsync(string code, GetIssueExportInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var from = input.From.HasValue && input.From.Value > period.DateFrom ? input.From.Value : period.DateFrom;
        var to = input.To.HasValue && input.To.Value < period.DateTo ? input.To.Value : period.DateTo;
        var query = await _issueQueries.CreateAsync(from, to, IssueQueryFactory.Merge(input.DepartmentId, input.DepartmentIds), input.IncludeSubDepartments, input.EmployeeId, IssueQueryFactory.Merge(input.AttendanceGroupId, input.AttendanceGroupIds), input.IssueTypes);
        var employee = input.EmployeeId.HasValue ? await _employees.GetAsync(input.EmployeeId.Value, includeDetails: true) : null;
        var account = employee?.FindExternalId(ExternalIdProvider.WeCom);
        var stream = await _exporter.WriteIssueXlsxAsync(period, query, input.Reviewed, input.Status, await DescribeIssueFilterAsync(input, to, employee, account));
        return new RemoteStreamContent(stream, await _exporter.BuildFileNameAsync(period, "xlsx", account, prefix: "attendance-issues"), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    /// <summary>异常导出筛选的可读描述，写进概况；文件里只出现名称，不出现 Id。没有任何筛选时为 null。组名取导出区间末那天的那一版。</summary>
    private async Task<string?> DescribeIssueFilterAsync(GetIssueExportInput input, DateOnly to, Employee? employee, string? account)
    {
        var parts = new List<string>();
        if (input.From.HasValue || input.To.HasValue)
            parts.Add($"日期：{input.From?.ToString("yyyy-MM-dd") ?? "周期首日"} 至 {input.To?.ToString("yyyy-MM-dd") ?? "周期末日"}");
        var departmentIds = IssueQueryFactory.Merge(input.DepartmentId, input.DepartmentIds);
        if (departmentIds.Count > 0)
        {
            var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
            var paths = departmentIds.Select(id => DepartmentPathText.Format(DepartmentPathText.Path(id, departments))).Select(path => path.Length == 0 ? "（已不存在的部门）" : path);
            parts.Add($"部门：{string.Join("、", paths)}{(input.IncludeSubDepartments ? "（含下级）" : "（不含下级）")}");
        }
        var groupIds = IssueQueryFactory.Merge(input.AttendanceGroupId, input.AttendanceGroupIds);
        if (groupIds.Count > 0)
        {
            var groups = (await _groups.GetListByIdsAsync(groupIds.ToList())).ToDictionary(g => g.Id);
            parts.Add($"考勤组：{string.Join("、", groupIds.Select(id => groups.GetValueOrDefault(id)?.AsOf(to).Name ?? "（已不存在的考勤组）"))}");
        }
        if (employee != null) parts.Add($"员工：{employee.Name}{(account == null ? "" : $"（{account}）")}");
        if (input.IssueTypes.Count > 0)
            parts.Add($"类型：{string.Join("、", PeriodExporter.IssueTypeOrder.Where(input.IssueTypes.Contains).Select(PeriodExporter.IssueTypeName))}");
        if (input.Reviewed.HasValue) parts.Add(input.Reviewed.Value ? "复核：已复核" : "复核：未复核");
        if (input.Status.HasValue) parts.Add(input.Status.Value == IssueStatus.Open ? "补卡状态：可补卡（含未设时限）" : "补卡状态：已过期");
        return parts.Count == 0 ? null : string.Join("；", parts);
    }

    public virtual async Task<IRemoteStreamContent> ExportSetupIssuesAsync(string code)
    {
        var period = await _manager.GetRequiredAsync(code);
        var (headers, rows) = await _exporter.BuildSetupIssueRowsAsync(period);
        return new RemoteStreamContent(new MemoryStream(CsvWriter.Write(headers, rows)), $"attendance-setup-issues-{code}.csv", "text/csv");
    }
}
