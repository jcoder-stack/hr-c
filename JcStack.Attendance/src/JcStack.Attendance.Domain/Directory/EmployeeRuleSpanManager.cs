using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Directory;

public class EmployeeRuleSpanManager : DomainService
{
    private readonly IEmployeeRuleSpanRepository _spans;
    private readonly IEmployeeRuleObservationRepository _observations;
    private readonly WeComRuleAssignmentWriter _weComRuleAssignments;

    public EmployeeRuleSpanManager(IEmployeeRuleSpanRepository spans, IEmployeeRuleObservationRepository observations, WeComRuleAssignmentWriter weComRuleAssignments)
    {
        _spans = spans;
        _observations = observations;
        _weComRuleAssignments = weComRuleAssignments;
    }

    /// <summary>
    /// 记下本批次的观测并重并受影响员工的规则段；同一批同一员工同一天重复观测以后者为准。
    /// 同步批次只写与这一天最新一条同步观测不同的观测：同步每次都把整段日子重新观测一遍，原样照写会让观测表每天多出几万行重复。
    /// 上传批次照旧全写，它们能回滚，回滚要靠逐批保留的观测退回上一批的结果。
    /// </summary>
    public virtual async Task RecordManyAsync(Guid importBatchId, ImportBatchOrigin origin,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>> observationsByEmployee,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), long>? ruleIds = null)
    {
        if (observationsByEmployee.Count == 0) return;

        var rows = new List<EmployeeRuleObservation>();
        foreach (var (employeeId, observations) in observationsByEmployee)
        {
            var latestPerDay = new SortedDictionary<DateOnly, string>();
            foreach (var (date, ruleName) in observations)
            {
                var name = Truncate(ruleName?.Trim());
                if (string.IsNullOrEmpty(name)) continue;
                latestPerDay[date] = name;
            }

            rows.AddRange(latestPerDay.Select(kv =>
                new EmployeeRuleObservation(GuidGenerator.Create(), CurrentTenant.Id, importBatchId, employeeId, kv.Key, kv.Value,
                    ruleIds != null && ruleIds.TryGetValue((employeeId, kv.Key), out var ruleId) ? ruleId : null)));
        }

        if (rows.Count == 0) return;
        var window = (rows.Min(r => r.Date), rows.Max(r => r.Date));

        if (origin == ImportBatchOrigin.Sync)
        {
            // 只和同步批次的最新一条比：若最新一条来自上传批次，它被回滚后这一天还得有本次同步的观测兜底
            var latest = (await _observations.GetLatestSyncedPerDayAsync(observationsByEmployee.Keys.ToList(), window.Item1, window.Item2, cancellationToken))
                .ToDictionary(o => (o.EmployeeId, o.Date));
            rows.RemoveAll(r => latest.TryGetValue((r.EmployeeId, r.Date), out var seen) && seen.RuleName == r.RuleName && seen.WeComRuleId == r.WeComRuleId);
        }

        // 立即落库：紧接着的重并要按库里的观测查询，留在变更跟踪器里的行查不到
        if (rows.Count > 0) await _observations.InsertManyAsync(rows, autoSave: true, cancellationToken: cancellationToken);
        // 没有新观测也照常重并：企微规则分配还取决于封账区间等观测以外的状态，同步是它定期刷新的入口
        await RebuildAsync(observationsByEmployee.Keys.ToList(), window, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// 按现存观测重算这些员工在 <paramref name="window"/> 一带的规则段，再据此重新生成他们的企微规则分配。一次导入动辄几百人，逐人一次查询加三次写会把导入拖成 N 轮往返。
    /// 导入、补绑回放、回滚都经过这里，企微规则分配因此不必在各条路径上分别维护。
    /// </summary>
    /// <param name="window">要重并的日期窗口：导入传本批观测的区间，回滚传被撤批次的观测区间。窗口外的段原样保留，所以观测只取窗口两侧各扩缓冲天数的范围。</param>
    /// <param name="clearWindow">窗口内的日子即使一条观测都不剩也要清段（回滚时为真）：这些日子的段本就是被撤批次带来的。</param>
    public virtual async Task RebuildAsync(IReadOnlyCollection<Guid> employeeIds, (DateOnly From, DateOnly To) window, bool clearWindow = false,
        CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return;

        var ids = employeeIds.Distinct().ToList();
        // 同一天被多个批次观测过时，晚写入的批次赢
        var observedRows = await _observations.GetListByEmployeesAsync(ids,
            window.From.AddDays(-AttendanceConsts.RuleSpanRebuildBufferDays),
            window.To.AddDays(AttendanceConsts.RuleSpanRebuildBufferDays), cancellationToken);
        // 每人每个规则名最近一次带 id 的观测：段上记它，改名前后的段靠同一个 id 认出是同一条规则
        var ruleIds = observedRows.Where(o => o.WeComRuleId.HasValue)
            .GroupBy(o => (o.EmployeeId, o.RuleName))
            .ToDictionary(g => g.Key, g => g.OrderBy(o => o.Date).ThenBy(o => o.CreationTime).Last().WeComRuleId!.Value);
        var observed = observedRows
            .GroupBy(o => o.EmployeeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<(DateOnly Date, string RuleName)>)g
                .OrderBy(o => o.Date).ThenBy(o => o.CreationTime).ThenBy(o => o.Id)
                .Select(o => (o.Date, o.RuleName)).ToList());

        var targets = new List<(Guid EmployeeId, IReadOnlyCollection<(DateOnly Date, string RuleName)> Observations, DateOnly From, DateOnly To)>();
        foreach (var employeeId in ids)
        {
            var observations = observed.GetValueOrDefault(employeeId, []);
            if (WindowOf(observations, clearWindow ? window : null) is not { } reconciled) continue;
            targets.Add((employeeId, observations, reconciled.From, reconciled.To));
        }

        if (targets.Count == 0) return;

        var existing = (await _spans.GetListByEmployeesAsync(targets.Select(t => t.EmployeeId).ToList(), cancellationToken)).ToLookup(s => s.EmployeeId);
        var writes = new Writes();
        foreach (var (employeeId, observations, from, to) in targets)
            Reconcile(writes, employeeId, existing[employeeId].ToList(), observations, (from, to), ruleIds);
        await ApplyAsync(writes, cancellationToken);

        // 段只在重并窗口内变化，窗口之前的分配不受影响
        await _weComRuleAssignments.RegenerateAsync(targets.Select(t => t.EmployeeId).ToList(), targets.Min(t => t.From), cancellationToken);
    }

    /// <summary>
    /// 重并只负责观测覆盖到的日期窗口；窗口外一天观测都没有，无从重算。
    /// 窗口取剩余观测的凸包（最早到最晚），而不是逐日并集：中间缺观测的日子也算这批观测的地盘，
    /// 否则企微导出里跳过的休息日会把窗口切碎，跨过这些日子的旧段就抹不掉。
    /// </summary>
    private static (DateOnly From, DateOnly To)? WindowOf(IReadOnlyCollection<(DateOnly Date, string RuleName)> observations, (DateOnly From, DateOnly To)? clearWindow)
    {
        if (observations.Count == 0) return clearWindow;
        var from = observations.Min(o => o.Date);
        var to = observations.Max(o => o.Date);
        return clearWindow is { } w ? (from < w.From ? from : w.From, to > w.To ? to : w.To) : (from, to);
    }

    private void Reconcile(Writes writes, Guid employeeId, IReadOnlyCollection<EmployeeRuleSpan> existing,
        IReadOnlyCollection<(DateOnly Date, string RuleName)> observations, (DateOnly From, DateOnly To) window,
        IReadOnlyDictionary<(Guid EmployeeId, string RuleName), long> ruleIds)
    {
        // 窗口内的段完全由观测决定（否则被回滚的日子会一直留在段里），窗口外原样保留：
        // 机制上线前落下的段没有观测来源，不能因为一次新导入被抹掉
        var outside = existing
            .SelectMany(s => DaysOf(s.DateFrom, s.DateTo).Where(d => d < window.From || d > window.To).Select(d => (s.RuleName, From: d, To: d)))
            .ToList();
        var merged = Merge(outside, observations);

        var pool = existing.ToList();
        foreach (var (ruleName, from, to) in merged)
        {
            // 同名段优先复用旧行，避免每次导入都换一批 Id
            var match = pool.FirstOrDefault(x => x.RuleName == ruleName && x.DateFrom == from)
                        ?? pool.FirstOrDefault(x => x.RuleName == ruleName);
            if (match == null)
            {
                writes.Inserts.Add(new EmployeeRuleSpan(GuidGenerator.Create(), CurrentTenant.Id, employeeId, ruleName, from, to)
                    .SetRuleId(ruleIds.TryGetValue((employeeId, ruleName), out var newId) ? newId : null));
                continue;
            }

            pool.Remove(match);
            // 这次没有带 id 的观测（文件导入）时保留段上原有的 id
            var ruleId = ruleIds.TryGetValue((employeeId, ruleName), out var seen) ? seen : match.WeComRuleId;
            if (match.DateFrom != from || match.DateTo != to || match.WeComRuleId != ruleId)
                writes.Updates.Add(match.SetRange(from, to).SetRuleId(ruleId));
        }

        writes.Deletes.AddRange(pool);
    }

    private static IEnumerable<DateOnly> DaysOf(DateOnly from, DateOnly to)
    {
        for (var day = from; day <= to; day = day.AddDays(1)) yield return day;
    }

    // 立即落库：紧接着生成企微规则分配要按库里的段查询
    private async Task ApplyAsync(Writes writes, CancellationToken cancellationToken)
    {
        if (writes.Updates.Count > 0) await _spans.UpdateManyAsync(writes.Updates, autoSave: true, cancellationToken: cancellationToken);
        if (writes.Deletes.Count > 0) await _spans.DeleteManyAsync(writes.Deletes, autoSave: true, cancellationToken: cancellationToken);
        if (writes.Inserts.Count > 0) await _spans.InsertManyAsync(writes.Inserts, autoSave: true, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// 观测日覆盖已有段：同名相邻或重叠则合并，异名则把旧段按该天切开。
    /// 段跨度有限（按月导入），逐日重算比逐段求交更难写错。
    /// </summary>
    public static List<(string RuleName, DateOnly From, DateOnly To)> Merge(
        IReadOnlyCollection<(string RuleName, DateOnly From, DateOnly To)> existing,
        IReadOnlyCollection<(DateOnly Date, string RuleName)> observations)
    {
        var byDay = new SortedDictionary<DateOnly, string>();
        foreach (var (ruleName, from, to) in existing)
            foreach (var day in DaysOf(from, to))
                byDay[day] = ruleName;

        foreach (var (date, ruleName) in observations)
        {
            var name = Truncate(ruleName?.Trim());
            if (string.IsNullOrEmpty(name))
                continue;
            byDay[date] = name;   // 同一天出现多次以后者为准
        }

        var result = new List<(string RuleName, DateOnly From, DateOnly To)>();
        foreach (var (day, name) in byDay)
        {
            if (result.Count > 0)
            {
                var last = result[^1];
                if (last.RuleName == name && last.To.AddDays(1) == day)
                {
                    result[^1] = (last.RuleName, last.From, day);
                    continue;
                }
            }

            result.Add((name, day, day));
        }

        return result;
    }

    // 规则段只是观测事实，超长的规则名截断记录即可；让实体构造在导入循环里抛出会连累整批打卡数据
    private static string? Truncate(string? name)
        => name is { Length: > AttendanceConsts.MaxExternalGroupNameLength } ? name[..AttendanceConsts.MaxExternalGroupNameLength] : name;

    private sealed class Writes
    {
        public List<EmployeeRuleSpan> Inserts { get; } = new();
        public List<EmployeeRuleSpan> Updates { get; } = new();
        public List<EmployeeRuleSpan> Deletes { get; } = new();
    }
}
