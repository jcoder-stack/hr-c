using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

public class RosterImportPlan
{
    public List<ImportOutcome> Outcomes { get; } = new();
    /// <summary>新建或换了部门的员工：部门 / 标签规则要对账。</summary>
    public List<Guid> ReconcileEmployeeIds { get; } = new();
    /// <summary>入离职日期变化的员工，供重排。</summary>
    public List<EmploymentChange> Changed { get; } = new();
}

/// <summary>企微在职花名册是员工与部门的唯一来源：建人、覆盖姓名 / 部门 / 职务 / 入职日期；在册即在职。</summary>
public class RosterImporter : DomainService
{
    private const int MaxListed = 20;
    private const string NameDuplicateMessage = "姓名与其他员工重复，未建档";
    private const string RenameDuplicateMessage = "姓名与其他员工重复，未改名";
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly EmployeeManager _manager;
    private readonly DepartmentPathResolver _paths;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly StaleDepartmentReporter _staleDepartments;

    public RosterImporter(IEmployeeRepository employees, IDepartmentRepository departments, EmployeeManager manager, DepartmentPathResolver paths,
        ITenantTimeZoneProvider tenantTimeZone, StaleDepartmentReporter staleDepartments)
    {
        _employees = employees; _departments = departments; _manager = manager; _paths = paths; _tenantTimeZone = tenantTimeZone;
        _staleDepartments = staleDepartments;
    }

    public virtual async Task<RosterImportPlan> RunAsync(RosterParseResult parsed, bool dryRun)
    {
        var plan = new RosterImportPlan();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, null, e.EmployeeExternalId, e.Message));

        var byAccount = new Dictionary<string, Employee>(StringComparer.Ordinal);
        var accounts = parsed.Rows.Select(r => r.Account).Distinct().ToList();
        if (accounts.Count > 0)
            foreach (var employee in await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, accounts))
                foreach (var ext in employee.ExternalIds.Where(x => x.Provider == ExternalIdProvider.WeCom))
                    byAccount[ext.Value] = employee;

        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        // 老部门路径的显示文本要按变化前的树走，不能等这次导入把新部门挂上去之后再读
        var departmentsById = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var session = await _paths.BeginAsync();
        var toInsert = new List<Employee>();
        var toUpdate = new List<Employee>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // 本次新建或改名占用的姓名：这些改动还没落库，查库看不到
        var claimedNames = new HashSet<string>(StringComparer.Ordinal);
        var keptLeft = new List<string>();
        var keptRehire = new List<string>();
        // 导入前的部门 → 本次花名册里原属该部门的每个人现在所在的部门；部门不在花名册时据此告诉 HR 人去了哪里
        var movedFrom = new Dictionary<Guid, List<MovedEmployee>>();

        foreach (var row in parsed.Rows)
        {
            if (!seen.Add(row.Account))
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, null, row.Account, "同一文件内账号重复")); continue; }

            // 同一行里两条路径可能落到同一个部门（如公司层级不同写法），按解析出的部门去重；
            // 显示文本要用这份去重后的列表，否则一个部门会在消息里重复出现
            var resolvedPaths = DepartmentPathResolver.SplitAll(row.DepartmentPath)
                .Select(segments => (Segments: segments, Department: session.Resolve(segments)))
                .Where(x => x.Department != null)
                .DistinctBy(x => x.Department!.Id)
                .ToList();
            var departments = resolvedPaths.Select(x => x.Department!).ToList();
            var newDepartmentIds = departments.Select(d => d.Id).ToList();
            var newDepartmentLabel = DepartmentPathText.Join(resolvedPaths.Select(x => x.Segments)) ?? "空";

            if (!byAccount.TryGetValue(row.Account, out var employee))
            {
                if (claimedNames.Contains(row.Name.Trim()))
                { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, null, row.Account, NameDuplicateMessage)); continue; }
                try { employee = await _manager.CreateAsync(CurrentTenant.Id, row.Name, ExternalIdProvider.WeCom, row.Account); }
                catch (BusinessException e) when (e.Code == AttendanceErrorCodes.EmployeeNameDuplicate)
                { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, null, row.Account, NameDuplicateMessage)); continue; }
                claimedNames.Add(employee.Name);
                employee.SetDepartments(departments.Select(d => (d.Id, d.Name)).ToList(), GuidGenerator.Create);
                employee.SetTitle(row.Title);
                employee.CorrectHireDate(row.HireDate);
                employee.MarkSeenInRoster(today);
                toInsert.Add(employee);
                plan.ReconcileEmployeeIds.Add(employee.Id);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Created, null, row.Account,
                    $"新建：部门 {newDepartmentLabel}；职务 {Show(row.Title)}；入职日期 {Show(row.HireDate)}", ForceReport: true));
                continue;
            }

            if (employee.Name != row.Name.Trim())
            {
                if (claimedNames.Contains(row.Name.Trim()) || await _employees.NameExistsAsync(row.Name.Trim()))
                { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, null, row.Account, RenameDuplicateMessage)); continue; }
                claimedNames.Add(row.Name.Trim());
            }

            var oldDepartmentIds = employee.DepartmentIdsInOrder();
            var now = resolvedPaths.Select(x => (x.Department!.Id, DepartmentPathText.Format(x.Segments))).ToList();
            foreach (var oldId in oldDepartmentIds)
            {
                if (!movedFrom.TryGetValue(oldId, out var moved)) movedFrom[oldId] = moved = new();
                moved.Add(new MovedEmployee(employee.Id, now));
            }
            // 有多段任职时，返聘日之前是上一段任职加离职空档。企微返聘常沿用最初入职日期，
            // 照搬会把入职日期改回返聘前、让空档重新算在职，所以早于当前段入职日期（或为空）的花名册入职日期不采用
            var keepsRehire = employee.Employments.Count > 1 && !(row.HireDate is { } rowHire && rowHire >= employee.HireDate);
            var hireDate = keepsRehire ? employee.HireDate : row.HireDate;
            var rehireNote = keepsRehire ? RehireNote(row.HireDate, employee.HireDate!.Value) : null;
            if (keepsRehire) keptRehire.Add(row.Account);

            // 在册不等于返聘：花名册可能是离职前导出的，离职日期也可能登记在将来。只有入职日期晚于离职日期才看得出回来了；
            // 企微返聘常沿用最初入职日期，这类人列进报告交给 HR 登记返聘，不替他们改回在职
            var staysLeft = employee.Status == EmployeeStatus.Left && employee.LeaveDate is { } leftOn && !(hireDate is { } hiredOn && hiredOn > leftOn);
            var changes = Diff(employee, row, hireDate, oldDepartmentIds, newDepartmentIds, newDepartmentLabel, departmentsById, staysLeft);
            if (staysLeft)
            {
                keptLeft.Add(row.Account);
                if (!oldDepartmentIds.SequenceEqual(newDepartmentIds)) plan.ReconcileEmployeeIds.Add(employee.Id);
                if (!dryRun)
                {
                    employee.SetName(row.Name);
                    employee.SetDepartments(departments.Select(d => (d.Id, d.Name)).ToList(), GuidGenerator.Create);
                    employee.SetTitle(row.Title);
                    AddChange(plan, EmploymentChange.Capture(employee, e => e.CorrectHireDate(hireDate)));
                    employee.MarkSeenInRoster(today);
                    toUpdate.Add(employee);
                }
                var note = $"仍在花名册，但入职日期不晚于离职日期 {employee.LeaveDate:yyyy-MM-dd}，未改回在职";
                if (rehireNote != null) note += "；" + rehireNote;
                plan.Outcomes.Add(changes.Count == 0
                    ? new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, note, ForceReport: true, SkipReason: ImportSkipReason.NoChange)
                    : new ImportOutcome(row.RowNo, ImportAction.Updated, null, row.Account, string.Join("；", changes) + "；" + note, ForceReport: true));
                continue;
            }
            if (changes.Count == 0)
            {
                // 在册日期是离职记录判断「是否上一段任职」的依据，无变化的行也要落库；它不算花名册字段，不进差异
                if (!dryRun && employee.RosterSeenOn != today)
                {
                    employee.MarkSeenInRoster(today);
                    toUpdate.Add(employee);
                }
                plan.Outcomes.Add(rehireNote == null
                    ? new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, "无变化", SkipReason: ImportSkipReason.NoChange)
                    : new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, rehireNote, ForceReport: true, SkipReason: ImportSkipReason.NoChange));
                continue;
            }

            if (!oldDepartmentIds.SequenceEqual(newDepartmentIds)) plan.ReconcileEmployeeIds.Add(employee.Id);

            if (!dryRun)
            {
                employee.SetName(row.Name);
                employee.SetDepartments(departments.Select(d => (d.Id, d.Name)).ToList(), GuidGenerator.Create);
                employee.SetTitle(row.Title);
                AddChange(plan, EmploymentChange.Capture(employee, e => ApplyRosterHire(e, hireDate)));
                employee.MarkSeenInRoster(today);
                toUpdate.Add(employee);
            }
            if (rehireNote != null) changes.Add(rehireNote);
            plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Updated, null, row.Account, string.Join("；", changes), ForceReport: true));
        }

        await AddWarningsAsync(plan, session, seen, today, departmentsById, movedFrom);
        if (keptLeft.Count > 0)
            plan.Outcomes.Add(Warning($"{keptLeft.Count} 名已离职员工仍在花名册，但入职日期不晚于离职日期，未改回在职；如是返聘，请在企微更正入职日期后重导，或在员工页登记返聘：", keptLeft));
        if (keptRehire.Count > 0)
            plan.Outcomes.Add(Warning($"{keptRehire.Count} 名返聘员工的企微入职日期早于系统登记的返聘日，保留返聘日：", keptRehire));

        if (!dryRun)
        {
            await session.SaveAsync();
            if (toInsert.Count > 0) await _employees.InsertManyAsync(toInsert);
            if (toUpdate.Count > 0) await _employees.UpdateManyAsync(toUpdate);
        }
        return plan;
    }

    /// <summary>花名册入职日期晚于离职日期是返聘，追加一段任职；其余按更正当前段入职日期处理，并恢复在职。</summary>
    private static void ApplyRosterHire(Employee employee, DateOnly? hireDate)
    {
        if (employee.Status == EmployeeStatus.Left && employee.LeaveDate is { } leftOn && hireDate is { } hiredOn && hiredOn > leftOn)
        {
            employee.Rehire(hiredOn);
            return;
        }
        employee.CorrectHireDate(hireDate);
        if (employee.Status == EmployeeStatus.Left) employee.ReopenEmployment();
    }

    private static void AddChange(RosterImportPlan plan, EmploymentChange change)
    {
        if (!change.Before.SequenceEqual(change.After)) plan.Changed.Add(change);
    }

    private static string RehireNote(DateOnly? rosterHireDate, DateOnly rehiredOn)
        => rosterHireDate is { } hire
            ? $"企微入职日期 {hire:yyyy-MM-dd} 早于返聘日 {rehiredOn:yyyy-MM-dd}，保留返聘日"
            : $"企微入职日期为空，保留返聘日 {rehiredOn:yyyy-MM-dd}";

    private static List<string> Diff(Employee e, RosterRow row, DateOnly? hireDate, IReadOnlyList<Guid> oldDepartmentIds, IReadOnlyList<Guid> newDepartmentIds,
        string newDepartmentLabel, IReadOnlyDictionary<Guid, Department> departmentsById, bool staysLeft)
    {
        var changes = new List<string>();
        if (e.Name != row.Name) changes.Add($"姓名 {e.Name} → {row.Name}");
        if (!oldDepartmentIds.SequenceEqual(newDepartmentIds))
            changes.Add($"部门 {DepartmentPathText.Join(e, departmentsById) ?? "空"} → {newDepartmentLabel}");
        if (e.Title != row.Title) changes.Add($"职务 {Show(e.Title)} → {Show(row.Title)}");
        if (e.HireDate != hireDate) changes.Add($"入职日期 {Show(e.HireDate)} → {Show(hireDate)}");
        if (staysLeft) return changes;
        if (e.LeaveDate != null) changes.Add($"离职日期 {Show(e.LeaveDate)} → 空");
        if (e.Status != EmployeeStatus.Active) changes.Add("状态 离职 → 在职");
        return changes;
    }

    private async Task AddWarningsAsync(RosterImportPlan plan, DepartmentPathSession session, IReadOnlySet<string> inRoster, DateOnly today,
        IReadOnlyDictionary<Guid, Department> departmentsBefore, IReadOnlyDictionary<Guid, List<MovedEmployee>> movedFrom)
    {
        if (session.Reparented.Count > 0)
            plan.Outcomes.Add(Warning($"已把 {session.Reparented.Count} 个原有一级部门挂到公司下：", session.Reparented.Select(d => d.Name)));

        // 在册即在职；不在册的人要么离职了、要么企微漏导，自动置离职会直接开始扣考勤，交给离职记录或人工处理
        var absent = (await _employees.GetActiveListAsync(includeDetails: true))
            .SelectMany(e => e.ExternalIds.Where(x => x.Provider == ExternalIdProvider.WeCom).Select(x => x.Value))
            .Where(a => !inRoster.Contains(a)).OrderBy(a => a, StringComparer.Ordinal).ToList();
        if (absent.Count > 0)
            plan.Outcomes.Add(Warning($"{absent.Count} 名系统在职员工不在本次花名册，请导入离职记录或核对：", absent));

        plan.Outcomes.AddRange(await _staleDepartments.ReportAsync(session, departmentsBefore, today, movedFrom));
    }

    private static ImportOutcome Warning(string head, IEnumerable<string> items)
    {
        var list = items.ToList();
        var shown = string.Join("、", list.Take(MaxListed)) + (list.Count > MaxListed ? " …" : "");
        return new ImportOutcome(0, ImportAction.Warning, null, null, head + shown);
    }

    private static string Show(string? s) => string.IsNullOrEmpty(s) ? "空" : s;
    private static string Show(DateOnly? d) => d?.ToString("yyyy-MM-dd") ?? "空";
}
