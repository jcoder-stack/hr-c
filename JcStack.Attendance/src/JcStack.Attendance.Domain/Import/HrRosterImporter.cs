using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using JcStack.Attendance.Settings;
using Volo.Abp;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Import;

public sealed record RosterMember(Guid EmployeeId, string? GroupName, DateOnly HireDate, DateOnly? LeaveDate);

public class HrRosterImportPlan
{
    public List<ImportOutcome> Outcomes { get; } = new();
    /// <summary>新建或换了部门的员工：部门 / 标签规则要对账（兜底来源）。</summary>
    public List<Guid> ReconcileEmployeeIds { get; } = new();
    /// <summary>入离职日期变化的员工，供重排。</summary>
    public List<EmploymentChange> Changed { get; } = new();
    /// <summary>本月花名册上的人与其考勤组原文，供生成花名册分配。</summary>
    public List<RosterMember> Members { get; } = new();
}

/// <summary>HR 月度花名册是员工与部门的唯一来源，也是完整的在职名单：按姓名加入离职日期认人，主档与任职区间随最新月份更新，
/// 最新月份里没有的在职员工登记离职；补导更早月份只补全任职区间，不改写。</summary>
public class HrRosterImporter : DomainService
{
    private const int MaxListed = 20;
    private readonly IEmployeeRepository _employees;
    private readonly EmployeeManager _manager;
    private readonly DepartmentPathResolver _paths;
    private readonly IDepartmentRepository _departments;
    private readonly IImportBatchRepository _batches;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly StaleDepartmentReporter _staleDepartments;
    private readonly ISettingProvider _settings;

    public HrRosterImporter(IEmployeeRepository employees, EmployeeManager manager, DepartmentPathResolver paths, IDepartmentRepository departments,
        IImportBatchRepository batches, ITenantTimeZoneProvider tenantTimeZone, StaleDepartmentReporter staleDepartments, ISettingProvider settings)
    {
        _employees = employees; _manager = manager; _paths = paths; _departments = departments; _batches = batches; _tenantTimeZone = tenantTimeZone;
        _staleDepartments = staleDepartments; _settings = settings;
    }

    public virtual async Task<HrRosterImportPlan> RunAsync(HrRosterParseResult parsed, DateOnly month, bool dryRun)
    {
        var plan = new HrRosterImportPlan();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, null, e.EmployeeExternalId, e.Message));

        var latest = await _batches.FindLatestHrRosterMonthAsync();
        var isLatest = latest == null || month >= latest.Value;
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());

        var all = await _employees.GetListAsync(includeDetails: true);
        // 同一人只按姓名识别，档案编号只做记录：HR 会整段重排档案编号、新人复用空出的号，拿它比对会把同一个人认成别人
        var byName = all.GroupBy(e => e.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var grouping = HrRosterPersons.Group(parsed.Rows);
        RejectUnidentifiable(grouping, byName);

        var departmentsBefore = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var rootName = (await _settings.GetOrNullAsync(AttendanceSettings.ImportHrRosterRootDepartment))?.Trim();
        if (string.IsNullOrEmpty(rootName)) rootName = null;
        var session = await _paths.BeginAsync();
        var toInsert = new List<Employee>();
        var toUpdate = new List<Employee>();
        var noArchiveRowNames = new List<string>();
        var emptyFirstLevelRows = new List<string>();
        var emptyMiddleLevelRows = new List<string>();
        var noDepartmentRows = new List<string>();
        // 导入前的部门 → 这次花名册里原属该部门的人现在挂在哪；部门不在花名册时据此告诉 HR 人去了哪里（仅最新月份需要）
        var movedFrom = new Dictionary<Guid, List<MovedEmployee>>();
        var rehired = new List<string>();
        var reopened = new List<string>();
        var keptInferred = new List<string>();
        var keptRehire = new List<string>();
        var mergedNames = new List<string>();
        var olderMismatch = new List<string>();
        var unmarkedPay = new List<string>();
        var ambiguousPay = new List<string>();

        foreach (var person in grouping.Persons)
        {
            var row = person.ProfileRow;
            var existing = byName.GetValueOrDefault(person.Name)?.Single();

            // 一级部门为空的人挂到花名册根部门下；没设根部门时全空的行无处可挂，不改部门
            IReadOnlyList<string> fullSegments = rootName == null ? row.DepartmentSegments
                : row.DepartmentSegments.Count == 0 && !row.FirstLevelDepartmentEmpty ? Array.Empty<string>()
                : new[] { rootName }.Concat(row.DepartmentSegments).ToList();
            // 补导更早月份不改已有员工的部门，只有新建的人才需要部门；提前解析会把旧组织结构的节点建出来
            var department = isLatest && fullSegments.Count > 0 ? session.Resolve(fullSegments) : null;
            if (person.MergedRowNos.Count > 0) mergedNames.Add($"{person.Name}（第 {string.Join("、", person.MergedRowNos)} 行）");

            if (existing == null)
            {
                if (!isLatest && fullSegments.Count > 0) department = session.Resolve(fullSegments);
                var created = await _manager.CreateAsync(CurrentTenant.Id, person.Name);
                ApplyProfile(created, row, department);
                NotePayMark(row, unmarkedPay, ambiguousPay);
                WriteNewSpans(created, person.Spans);
                created.MarkOnRosterMonth(monthStart);
                // 在册同步日期代表最新一次在职花名册，补导更早月份新建的人不能把它往后推
                if (isLatest) created.MarkSeenInRoster(today);
                toInsert.Add(created);
                NoteEmptyFirstLevel(row, department, emptyFirstLevelRows, noDepartmentRows);
                NoteEmptyMiddleLevel(row, department, emptyMiddleLevelRows);
                plan.ReconcileEmployeeIds.Add(created.Id);
                plan.Members.Add(Member(created.Id, person));
                AddRowOutcomes(plan, person, ImportAction.Created, $"新建：{person.Name}", forceReport: true);
                if (row.ArchiveNo == null) noArchiveRowNames.Add(person.Name);
                continue;
            }

            var oldDepartments = existing.DepartmentIdsInOrder();
            if (isLatest)
            {
                var pending = HrRosterSpanReconciler.Unrecorded(existing.Employments, person.Spans);
                var decision = HrRosterSpanReconciler.Decide(existing, pending[0], monthStart);
                // 对不上的人不改动、不生成当月分配；他在文件里，也不会被当成「不在花名册」判离职
                if (decision.Match == RosterSpanMatch.Conflict)
                {
                    var last = existing.Employments[^1];
                    AddRowOutcomes(plan, person, ImportAction.Failed,
                        $"入离职日期与系统对不上（系统：{Show(last.HireDate)}～{Show(last.LeaveDate)}），请核对");
                    continue;
                }
                if (decision.Match == RosterSpanMatch.Rehire) rehired.Add($"{person.Name}（上次离职 {existing.LeaveDate:yyyy-MM-dd}）");
                // 一行在职后面还跟着别的段时，前一段必有离职日期，所以 KeepInferredLeave 只出现在单独一行在职
                if (decision.KeepInferredLeave) keptInferred.Add($"{person.Name}（暂定离职 {existing.LeaveDate:yyyy-MM-dd}）");
                else if (pending[0].LeaveDate == null && (decision.Match == RosterSpanMatch.SameSpanAfterLeave
                    || existing.IsLeaveInferred && decision.Match == RosterSpanMatch.SameSpan)) reopened.Add(person.Name);
                if (decision.KeepSystemHireDate) keptRehire.Add(person.Name);
                NotePayMark(row, unmarkedPay, ambiguousPay);
                if (!dryRun)
                {
                    ApplyProfile(existing, row, department);
                    var change = EmploymentChange.Capture(existing, e => HrRosterSpanReconciler.Apply(e, decision, pending));
                    if (!change.Before.SequenceEqual(change.After)) plan.Changed.Add(change);
                    existing.MarkSeenInRoster(today);
                }

                // 没填部门的行不改员工部门，也就谈不上「从旧部门调走」
                if (department != null)
                {
                    var nowLabel = new List<(Guid Id, string Label)> { (department.Id, DepartmentPathText.Format(fullSegments)) };
                    foreach (var oldId in oldDepartments)
                    {
                        if (!movedFrom.TryGetValue(oldId, out var moved)) movedFrom[oldId] = moved = new();
                        moved.Add(new MovedEmployee(existing.Id, nowLabel));
                    }
                    if (!oldDepartments.SequenceEqual(new[] { department.Id })) plan.ReconcileEmployeeIds.Add(existing.Id);
                }
                NoteEmptyFirstLevel(row, department, emptyFirstLevelRows, noDepartmentRows);
                NoteEmptyMiddleLevel(row, department, emptyMiddleLevelRows);
            }
            else
            {
                var older = HrRosterSpanReconciler.PlanOlderMonth(existing, person.Spans, existing.LastRosterMonth >= latest, monthStart);
                if (older.UncoveredDays.Count > 0)
                    olderMismatch.Add($"{person.Name}（{older.UncoveredDays[0]:yyyy-MM-dd}～{older.UncoveredDays[^1]:yyyy-MM-dd} 系统记为不在职）");
                if (!dryRun)
                {
                    // 主档只随最新月份：员工还没有档案号时才用旧表的补上，其它字段不动
                    if (row.ArchiveNo != null && existing.ArchiveNo == null) AttachArchiveNoOnly(existing, row);
                    var change = EmploymentChange.Capture(existing, e => HrRosterSpanReconciler.ApplyOlderMonth(e, older));
                    if (!change.Before.SequenceEqual(change.After)) plan.Changed.Add(change);
                }
            }

            if (!dryRun)
            {
                existing.MarkOnRosterMonth(monthStart);
                toUpdate.Add(existing);
            }
            plan.Members.Add(Member(existing.Id, person));
            AddRowOutcomes(plan, person, ImportAction.Updated, person.Name);
            if (row.ArchiveNo == null) noArchiveRowNames.Add(person.Name);
        }

        if (isLatest) MarkMissingAsLeft(plan, all, parsed, monthStart, dryRun, toUpdate);
        AddWarning(plan, rehired, "人按返聘处理（接回原档案、新开一段任职）：");
        AddWarning(plan, reopened, "人离职已撤销、恢复在职：");
        AddWarning(plan, keptInferred, "人花名册没有离职日期，但企微打卡接口查不到账号（301023），保留推断的离职日期，请核对：");
        AddWarning(plan, keptRehire, "人花名册入职日期早于上次离职日期，已保留返聘日期，请核对：");
        AddWarning(plan, mergedNames, "个姓名有多条记录，已合并为同一人，请核对：");
        AddWarning(plan, olderMismatch, "人与系统任职记录不一致，未改动，请核对：");
        AddWarning(plan, unmarkedPay, "人没有标计薪方式，月报里留在月薪考勤统计：");
        AddWarning(plan, ambiguousPay, "人标了多种计薪方式，未改动，请核对：");

        if (rootName != null && isLatest)
        {
            var oldRoots = FindOldRootsHoldingFirstLevels(departmentsBefore.Values, rootName, parsed.Rows);
            if (oldRoots.Count > 0)
            {
                var oldNames = string.Join("、", oldRoots.Select(n => $"「{n}」"));
                plan.Outcomes.Add(Warning($"花名册根部门「{rootName}」不存在，将新建；现有的一级部门挂在{oldNames}下，不会自动挪过去，导入后会在「{rootName}」下新建同名部门。如是改名，请先把部门{oldNames}改名为「{rootName}」", Array.Empty<string>()));
            }
        }
        if (rootName != null && session.Reparented.Count > 0)
            plan.Outcomes.Add(Warning($"{session.Reparented.Count} 个原有一级部门已挂到花名册根部门「{rootName}」下：", session.Reparented.Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal)));
        if (emptyFirstLevelRows.Count > 0)
            plan.Outcomes.Add(Warning(rootName != null
                ? $"{emptyFirstLevelRows.Count} 行一级部门为空，已挂到花名册根部门「{rootName}」下："
                : $"{emptyFirstLevelRows.Count} 行一级部门为空，已按其余层级挂部门（未设置花名册根部门）：", emptyFirstLevelRows));
        if (emptyMiddleLevelRows.Count > 0)
            plan.Outcomes.Add(Warning($"{emptyMiddleLevelRows.Count} 行二级部门为空，三级部门已直接挂到一级下：", emptyMiddleLevelRows));
        if (noDepartmentRows.Count > 0)
            plan.Outcomes.Add(Warning($"{noDepartmentRows.Count} 行部门全为空且未设置花名册根部门，未设置部门：", noDepartmentRows));
        if (noArchiveRowNames.Count > 0)
            plan.Outcomes.Add(Warning($"{noArchiveRowNames.Count} 行没有档案编号，已按姓名识别，请在花名册补充档案编号：", noArchiveRowNames));
        if (isLatest) plan.Outcomes.AddRange(await _staleDepartments.ReportAsync(session, departmentsBefore, today, movedFrom));

        if (!dryRun)
        {
            await session.SaveAsync();
            if (toInsert.Count > 0) await _employees.InsertManyAsync(toInsert);
            if (toUpdate.Count > 0) await _employees.UpdateManyAsync(toUpdate);
        }
        return plan;
    }

    /// <summary>系统里姓名唯一，认不出是谁就整份拒绝：花名册是完整名单，少导几行会把这几个人当成「不在花名册」判离职。</summary>
    private static void RejectUnidentifiable(RosterPersonGrouping grouping, Dictionary<string, List<Employee>> byName)
    {
        if (grouping.OpenRowsSharingName.Count > 0)
            throw new BusinessException(AttendanceErrorCodes.HrRosterOpenRowsShareName)
                .WithData("Names", Join(grouping.OpenRowsSharingName.Select(x => $"{x.Name}（第 {string.Join("、", x.RowNos)} 行）")));
        var several = grouping.Persons.Where(p => byName.TryGetValue(p.Name, out var list) && list.Count > 1)
            .Select(p => $"{p.Name}（第 {string.Join("、", p.Rows.Select(r => r.RowNo))} 行）").ToList();
        if (several.Count > 0)
            throw new BusinessException(AttendanceErrorCodes.HrRosterNameMatchesSeveralEmployees).WithData("Names", Join(several));
    }

    private static string Join(IEnumerable<string> items)
    {
        var list = items.ToList();
        return string.Join("、", list.Take(MaxListed)) + (list.Count > MaxListed ? " …" : "");
    }

    private static void WriteNewSpans(Employee employee, IReadOnlyList<RosterSpan> spans)
    {
        employee.CorrectHireDate(spans[0].HireDate);
        if (spans[0].LeaveDate is { } leave) employee.Terminate(leave);
        foreach (var span in spans.Skip(1))
        {
            employee.Rehire(span.HireDate);
            if (span.LeaveDate is { } later) employee.Terminate(later);
        }
    }

    /// <summary>当月花名册分配从这个人最早一段的入职日期起、到最后一段的离职日期止；中间的离职空档由 IsActiveOn 排除，不切分配。</summary>
    private static RosterMember Member(Guid employeeId, RosterPerson person)
        => new(employeeId, person.ProfileRow.GroupName, person.Spans[0].HireDate, person.Spans[^1].LeaveDate);

    /// <summary>同一人的每一行都要有结果：主行写结论，其余行指向主行。</summary>
    private static void AddRowOutcomes(HrRosterImportPlan plan, RosterPerson person, ImportAction action, string message, bool forceReport = false)
    {
        foreach (var r in person.Rows)
            plan.Outcomes.Add(new ImportOutcome(r.RowNo, action, null, r.ArchiveNo,
                r.RowNo == person.ProfileRow.RowNo ? message : $"{message}（与第 {person.ProfileRow.RowNo} 行为同一人）", ForceReport: forceReport));
    }

    private static void AddWarning(HrRosterImportPlan plan, List<string> items, string head)
    {
        if (items.Count > 0) plan.Outcomes.Add(Warning($"{items.Count} {head}", items));
    }

    private static string Show(DateOnly? d) => d?.ToString("yyyy-MM-dd") ?? "空";

    /// <summary>花名册是完整名单：系统里在职、文件里却没有这个姓名的人就是离职了。离职日期取上次在册月份的月末；
    /// 没有上次在册月份、或上次就是本月（同月改了文件重导）时取本月前一天。文件有解析失败的行时认不出那几行是谁，一个都不判。</summary>
    private static void MarkMissingAsLeft(HrRosterImportPlan plan, List<Employee> all, HrRosterParseResult parsed, DateOnly monthStart, bool dryRun, List<Employee> toUpdate)
    {
        var names = parsed.Rows.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var inferred = all.Where(e => e.IsLeaveInferred && !names.Contains(e.Name)).OrderBy(e => e.Name, StringComparer.Ordinal)
            .Select(e => $"{e.Name}（暂定离职 {e.LeaveDate:yyyy-MM-dd}）").ToList();
        AddWarning(plan, inferred, "名企微推断离职的员工不在本月花名册，离职日期保留推断值，请核对：");
        var missing = all.Where(e => e.Status == EmployeeStatus.Active && !names.Contains(e.Name)).ToList();
        if (missing.Count == 0) return;
        if (parsed.Errors.Count > 0)
        {
            plan.Outcomes.Add(Warning($"有 {parsed.Errors.Count} 行解析失败，本次未处理不在花名册的人员（{missing.Count} 人），请修正后重导", Array.Empty<string>()));
            return;
        }
        var left = new List<string>();
        var notLeft = new List<string>();
        foreach (var e in missing.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var leave = e.LastRosterMonth is { } last && last < monthStart ? last.AddMonths(1).AddDays(-1) : monthStart.AddDays(-1);
            var label = e.ArchiveNo == null ? e.Name : $"{e.ArchiveNo} {e.Name}";
            if (e.HireDate is { } hire && leave < hire) { notLeft.Add($"{label}（入职 {hire:yyyy-MM-dd}）"); continue; }
            left.Add($"{label}（离职 {leave:yyyy-MM-dd}）");
            if (dryRun) continue;
            plan.Changed.Add(EmploymentChange.Capture(e, x => x.Terminate(leave)));
            toUpdate.Add(e);
        }
        AddWarning(plan, left, "名员工不在本月花名册，已按离职处理：");
        AddWarning(plan, notLeft, "名员工不在本月花名册，但入职日期晚于推算的离职日期，未登记离职，请核对：");
    }

    private void ApplyProfile(Employee employee, HrRosterRow row, Department? department)
    {
        employee.SetName(row.Name);
        employee.SetTitle(row.Title);
        employee.SetRosterProfile(row.ArchiveNo, row.Gender, row.Grade, row.Factory, row.GroupName);
        if (department != null) employee.SetDepartments(new[] { (department.Id, department.Name) }, GuidGenerator.Create);
        if (row.PayMark is { State: not PayMarkState.Ambiguous } mark) employee.SetPayType(mark.Value);
        if (row.HasLaborEntityColumn) employee.SetLaborEntity(row.LaborEntity);
    }

    private static void NotePayMark(HrRosterRow row, List<string> unmarked, List<string> ambiguous)
    {
        if (row.PayMark?.State == PayMarkState.Unmarked) unmarked.Add(row.Name);
        else if (row.PayMark?.State == PayMarkState.Ambiguous) ambiguous.Add(row.Name);
    }

    /// <summary>补导早于最新月份的花名册、员工还没有档案号时：只把档案号接上，姓名、职务、部门都不动——
    /// 主档以最新月份为准，旧月份的补导不该把它们改回旧值。</summary>
    private static void AttachArchiveNoOnly(Employee employee, HrRosterRow row)
        => employee.SetRosterProfile(row.ArchiveNo, employee.Gender, employee.Grade, employee.Factory, employee.RosterGroupName);

    /// <summary>一级部门为空的行：挂上了部门的记入前者，部门全空又没有根部门可挂的记入后者。</summary>
    private static void NoteEmptyFirstLevel(HrRosterRow row, Department? department, List<string> attached, List<string> unattached)
    {
        if (!row.FirstLevelDepartmentEmpty) return;
        (department != null ? attached : unattached).Add(RowLabel(row));
    }

    /// <summary>二级为空而三级有值的行：三级直接挂到一级下，可能与同名的真二级合并，只记已挂上部门的行。</summary>
    private static void NoteEmptyMiddleLevel(HrRosterRow row, Department? department, List<string> attached)
    {
        if (row.MiddleLevelDepartmentEmpty && department != null) attached.Add(RowLabel(row));
    }

    /// <summary>设置的根部门还不存在，但别的顶级部门下已有与本文件一级部门同名的子部门：多半是根部门改了名，返回这些顶级部门的名称。</summary>
    private static List<string> FindOldRootsHoldingFirstLevels(IEnumerable<Department> existing, string rootName, IEnumerable<HrRosterRow> rows)
    {
        var all = existing.ToList();
        if (all.Any(d => d.ParentId == null && d.Name == rootName)) return new List<string>();
        var firstLevels = rows.Where(r => r.DepartmentSegments.Count > 0 && !r.FirstLevelDepartmentEmpty).Select(r => r.DepartmentSegments[0]).ToHashSet();
        var topLevelById = all.Where(d => d.ParentId == null).ToDictionary(d => d.Id, d => d.Name);
        return all.Where(d => d.ParentId is { } pid && topLevelById.ContainsKey(pid) && firstLevels.Contains(d.Name))
            .Select(d => topLevelById[d.ParentId!.Value]).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    private static string RowLabel(HrRosterRow row) => row.ArchiveNo ?? row.Name;

    private static ImportOutcome Warning(string head, IEnumerable<string> items)
        => new(0, ImportAction.Warning, null, null, head + Join(items));
}
