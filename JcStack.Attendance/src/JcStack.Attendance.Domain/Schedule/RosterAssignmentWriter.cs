using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

public sealed record RosterAssignmentOutcome(IReadOnlyList<Guid> AffectedEmployeeIds, IReadOnlyList<ImportOutcome> Warnings);

/// <summary>按月花名册写花名册来源的分配：组名按导入月份当月有效的规则对应表解析，对不上或登记为忽略的人本月不留花名册分配，落到下一级来源。</summary>
public class RosterAssignmentWriter : DomainService
{
    private const int MaxListed = 20;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly RuleNameMatcher _ruleNames;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly IImportBatchRepository _batches;

    public RosterAssignmentWriter(IEmployeeAssignmentRepository assignments, RuleNameMatcher ruleNames, IClosedPeriodGuard closedPeriods, IImportBatchRepository batches)
    {
        _assignments = assignments; _ruleNames = ruleNames; _closedPeriods = closedPeriods; _batches = batches;
    }

    public virtual async Task<RosterAssignmentOutcome> ApplyAsync(DateOnly month, IReadOnlyList<RosterMember> members, Guid importBatchId, bool dryRun)
    {
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var warnings = new List<ImportOutcome>();
        if (members.Count == 0) return new RosterAssignmentOutcome(Array.Empty<Guid>(), warnings);
        // 同一人不能在本批里出现两次：第二次会拿第一次处理前的快照去 diff，把已经删改过的行当成还在
        members = members.DistinctBy(m => m.EmployeeId).ToList();

        // 封账后的排班与结果已定格，改分配只会让配置与已封的数字对不上
        if ((await _closedPeriods.GetClosedRangesAsync(monthStart, monthEnd)).Count > 0)
        {
            warnings.Add(new ImportOutcome(0, ImportAction.Warning, null, null, $"{monthStart:yyyy-MM} 已封账，本月花名册考勤组未写入分配"));
            return new RosterAssignmentOutcome(Array.Empty<Guid>(), warnings);
        }

        // 本批尚未入库，查到的最晚月份就是此前导过的
        var laterMonthsImported = await _batches.FindLatestHrRosterMonthAsync() is { } latest && latest > monthStart;
        var mappings = await _ruleNames.LoadAsync();
        var unmatched = new Dictionary<string, int>(StringComparer.Ordinal);
        var existingByEmployee = (await _assignments.GetListByEmployeesInRangeAsync(members.Select(m => m.EmployeeId).Distinct().ToList(), DateOnly.MinValue, DateOnly.MaxValue))
            .Where(a => a.Source == AssignmentSource.Roster).ToLookup(a => a.EmployeeId);
        var affected = new List<Guid>();

        foreach (var member in members)
        {
            var mapped = mappings.Resolve(member.GroupName, monthStart);
            var groupId = mapped.Outcome == MappingOutcome.Mapped ? mapped.GroupId : null;
            if (mapped.Outcome == MappingOutcome.Unregistered)
            {
                var label = string.IsNullOrWhiteSpace(member.GroupName) ? "（空）" : member.GroupName!.Trim();
                unmatched[label] = unmatched.GetValueOrDefault(label) + 1;
            }

            var rows = existingByEmployee[member.EmployeeId].ToDictionary(a => a.Id);
            var existing = rows.Values.Select(a => new AssignmentSegment(a.Id, a.AttendanceGroupId, a.EffectiveDate, a.ExpiryDate)).ToList();
            var changes = AssignmentSegments.Diff(existing, RosterAssignmentPlanner.Apply(existing, monthStart, groupId, member.HireDate, member.LeaveDate, laterMonthsImported));
            if (changes.Count == 0) continue;
            affected.Add(member.EmployeeId);
            if (dryRun) continue;

            await AssignmentSegments.ApplyAsync(_assignments, changes, rows, c => new EmployeeAssignment(GuidGenerator.Create(), CurrentTenant.Id, member.EmployeeId, c.GroupId,
                c.From, c.To, AssignmentSource.Roster, ruleId: null, importBatchId: importBatchId));
        }

        if (unmatched.Count > 0)
        {
            var items = unmatched.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}（{kv.Value} 人）").ToList();
            warnings.Add(new ImportOutcome(0, ImportAction.Warning, null, null,
                $"{unmatched.Count} 个花名册考勤组名在规则对应表里没有当月有效的登记，这些人本月不按花名册分配：{string.Join("、", items.Take(MaxListed))}{(items.Count > MaxListed ? " …" : "")}"));
        }
        return new RosterAssignmentOutcome(affected, warnings);
    }
}
