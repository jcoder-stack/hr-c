using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

public class TerminationImportPlan
{
    public List<ImportOutcome> Outcomes { get; } = new();
    public List<EmploymentChange> Changed { get; } = new();
}

/// <summary>企微离职记录：给已建档员工登记最近一次离职；未建档的账号新建为离职员工，让历史打卡与审批能对上人。</summary>
public class TerminationImporter : DomainService
{
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private const string NameDuplicateMessage = "姓名与其他员工重复，未建档";
    private readonly EmployeeManager _manager;

    public TerminationImporter(IEmployeeRepository employees, IDepartmentRepository departments, EmployeeManager manager)
    {
        _employees = employees; _departments = departments; _manager = manager;
    }

    public virtual async Task<TerminationImportPlan> RunAsync(TerminationParseResult parsed, bool dryRun)
    {
        var plan = new TerminationImportPlan();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, null, e.EmployeeExternalId, e.Message));

        var latest = parsed.Rows.GroupBy(r => r.Account).ToDictionary(g => g.Key, g => g.MaxBy(r => r.LeaveDate)!);
        var byAccount = new Dictionary<string, Employee>(StringComparer.Ordinal);
        if (latest.Count > 0)
            foreach (var employee in await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, latest.Keys.ToList()))
                foreach (var ext in employee.ExternalIds.Where(x => x.Provider == ExternalIdProvider.WeCom))
                    byAccount[ext.Value] = employee;

        var latestRoster = latest.Count > 0 ? await _employees.GetLatestRosterSeenOnAsync() : null;
        var toUpdate = new List<Employee>();
        var toInsert = new List<Employee>();
        var created = 0;
        var createdNames = new HashSet<string>(StringComparer.Ordinal);
        ILookup<string, Department>? departmentsByName = null;
        foreach (var row in parsed.Rows)
        {
            if (!ReferenceEquals(latest[row.Account], row))
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, "已有更晚的离职记录", SkipReason: ImportSkipReason.NoChange)); continue; }
            if (!byAccount.TryGetValue(row.Account, out var employee))
            {
                // 「未建档」就是从未出现在任何一次花名册里；一次花名册都没导过时，今天在职的返聘人员也会落到这里
                if (latestRoster is null)
                { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, "尚未导入在职花名册，先导入花名册再导入离职记录", SkipReason: ImportSkipReason.AccountNotInRoster)); continue; }
                // 本次先建的人还没落库，查库看不到；干跑不建人，也要照样查库
                if (!createdNames.Add(row.Name.Trim()) || await _employees.NameExistsAsync(row.Name.Trim()))
                { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, null, row.Account, NameDuplicateMessage)); continue; }
                departmentsByName ??= (await _departments.GetListAsync()).ToLookup(d => d.Name, StringComparer.Ordinal);
                var (department, note) = MatchDepartment(row.DepartmentName, departmentsByName);
                if (!dryRun)
                {
                    var leaver = await _manager.CreateAsync(CurrentTenant.Id, row.Name, ExternalIdProvider.WeCom, row.Account);
                    if (department != null) leaver.SetDepartments([(department.Id, department.Name)], GuidGenerator.Create);
                    leaver.SetTitle(row.Title);
                    leaver.Terminate(row.LeaveDate);
                    toInsert.Add(leaver);
                }
                created++;
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Created, null, row.Account,
                    $"新建离职员工：离职日期 {row.LeaveDate:yyyy-MM-dd}；{note}", ForceReport: true));
                continue;
            }
            // 企微返聘后花名册沿用最初的入职日期，入职日期判断不出返聘；人在最近一次花名册里就说明更早的离职已经过去。
            // 只认最近一次花名册：不在其中的人即使更早在册过，也可能已经离职
            if (employee.Status == EmployeeStatus.Active && latestRoster is { } synced && employee.RosterSeenOn == synced && row.LeaveDate < synced)
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, $"仍在最近一次在职花名册中（{synced:yyyy-MM-dd}），离职记录属于上一段任职", ForceReport: true, SkipReason: ImportSkipReason.NoChange)); continue; }
            // 离职后又返聘：花名册已经给了更晚的入职日期，这条离职记录属于上一段任职
            if (employee.HireDate is { } hire && row.LeaveDate < hire)
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, $"离职后已返聘（入职 {hire:yyyy-MM-dd}）", ForceReport: true, SkipReason: ImportSkipReason.NoChange)); continue; }
            if (employee.LeaveDate == row.LeaveDate && employee.Status == EmployeeStatus.Left)
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, "无变化", SkipReason: ImportSkipReason.NoChange)); continue; }

            var message = $"离职日期 {employee.LeaveDate?.ToString("yyyy-MM-dd") ?? "空"} → {row.LeaveDate:yyyy-MM-dd}"
                + (employee.Status == EmployeeStatus.Left ? "" : "；状态 在职 → 离职");
            // 干跑也会提交 UoW，已跟踪实体上的改动会被保存，所以只在实跑时修改
            if (!dryRun)
            {
                plan.Changed.Add(EmploymentChange.Capture(employee, e => e.Terminate(row.LeaveDate)));
                toUpdate.Add(employee);
            }
            plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Updated, null, row.Account, message, ForceReport: true));
        }

        if (created > 0)
            plan.Outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null,
                $"按 {latestRoster:yyyy-MM-dd} 的在职花名册判断，{created} 个账号未建档，已新建为离职员工；该日期之后入职或返聘的人如被误建，导入最新花名册即可更正"));

        if (toInsert.Count > 0) await _employees.InsertManyAsync(toInsert);
        if (toUpdate.Count > 0) await _employees.UpdateManyAsync(toUpdate);
        return plan;
    }

    /// <summary>离职时部门只有末级名；只认唯一同名部门，不新建——历史离职人员的部门大多已撤销。</summary>
    private static (Department? Department, string Note) MatchDepartment(string? name, ILookup<string, Department> byName)
    {
        if (name is null) return (null, "部门 空");
        var matches = byName[name].ToList();
        return matches.Count switch
        {
            1 => (matches[0], $"部门 {name}"),
            0 => (null, $"部门 {name} 未找到，未挂部门"),
            _ => (null, $"部门 {name} 有 {matches.Count} 个同名，未挂部门")
        };
    }
}
