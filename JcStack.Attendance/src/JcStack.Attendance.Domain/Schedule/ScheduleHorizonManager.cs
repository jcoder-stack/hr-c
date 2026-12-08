using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Schedule;

/// <summary>地平线检查的结果。参与判定的人数单独带出来，是为了把「没人可评估」与「真的没缺口」在日志里分开——
/// 目录批量失活或考勤组被误删时，前者不该被读成地平线健康。
/// 用引用类型而非值类型：替身漏配时返回 null 会让用例在断言前就炸，而不是静默走进「没人可评估」分支。</summary>
public sealed record ScheduleHorizonCheck(int ExpectedEmployeeCount, IReadOnlyCollection<ScheduleHorizonGap> Gaps);

/// <summary>回答「谁在什么区间该有排班行」，据此算出地平线缺口与配置变更后的重排上界。
/// 排班的解析、生成与探针在 <see cref="ScheduleManager"/>。</summary>
public class ScheduleHorizonManager : DomainService
{
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IEmployeeRepository _employees;
    private readonly ISettingProvider _settingProvider;

    public ScheduleHorizonManager(IEmployeeAssignmentRepository assignments, IAttendanceGroupRepository groups,
        IEmployeeDayScheduleRepository schedules, IEmployeeRepository employees, ISettingProvider settingProvider)
    {
        _assignments = assignments;
        _groups = groups;
        _schedules = schedules;
        _employees = employees;
        _settingProvider = settingProvider;
    }

    /// <summary>地平线里还没生成的那段缺口。按员工各自的窗口逐个比对覆盖情况，中间断开的区段也算缺口——
    /// 只看每人的末日会把空洞漏掉：末日到了地平线不代表中间没缺。
    /// 参与判定的是各自窗口落在 [today, horizonEnd] 内的员工，窗口之外的日子不该有排班行，不算这个工作者的责任；
    /// 分配提前失效的员工窗口会收窄到失效日，其窗口内的洞仍由这个工作者负责。</summary>
    public virtual async Task<ScheduleHorizonCheck> FindHorizonGapsAsync(DateOnly today, int horizonMonths, CancellationToken cancellationToken = default)
    {
        var horizonEnd = today.AddMonths(horizonMonths);
        // 地平线月数被误配成 0 或负数时，today 可能已经晚于 horizonEnd，直接短路，避免打出必然空集的查询
        if (today > horizonEnd) return new ScheduleHorizonCheck(0, Array.Empty<ScheduleHorizonGap>());

        var windows = await GetHorizonWindowsAsync(today, horizonEnd, cancellationToken);
        if (windows.Count == 0) return new ScheduleHorizonCheck(0, Array.Empty<ScheduleHorizonGap>());

        var coverage = await _schedules.GetCoverageAsync(windows.Select(w => w.EmployeeId).ToList(), today, horizonEnd, cancellationToken);
        var gaps = ScheduleHorizonPlanner.FindGaps(horizonEnd, windows, coverage);
        return new ScheduleHorizonCheck(windows.Count, gaps);
    }

    /// <summary>每个员工在 [from, to] 里真正应该持有排班行的那段子区间：分配下月才生效、月中到期、
    /// 或本人离职，都会把窗口收窄在区间内部——拿区间整段跟每个人比对，会把这些合法空缺当成缺口。
    /// 分配指向的组已删除的那部分分配不算数（组停用不影响，与 <see cref="ScheduleGenerator.ResolveGroup"/> 同一口径）；
    /// 不该在这段区间内持有任何排班行的员工不出现在结果里。
    /// 默认组配置了且那个组还在时，分配生效前、失效后的日子 <see cref="ScheduleGenerator"/> 会回落到默认组照常产出决策，
    /// 窗口因此不因分配的生效日与失效日收窄；没有可回落的默认组时仍按分配收窄。离职日不受此影响，始终收窄终点。</summary>
    public virtual async Task<List<EmployeeScheduleWindow>> GetHorizonWindowsAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var defaultGroupId = await GetDefaultGroupIdAsync();
        var candidates = await GetScheduledEmployeeIdsAsync(from, to, defaultGroupId);
        if (candidates.Count == 0) return new List<EmployeeScheduleWindow>();

        var existingGroupIds = (await _groups.GetListAsync(includeDetails: false, cancellationToken)).Select(g => g.Id).ToHashSet();
        var hasDefaultFallback = defaultGroupId.HasValue && existingGroupIds.Contains(defaultGroupId.Value);
        var assignmentsByEmployee = (await _assignments.GetListByEmployeesInRangeAsync(candidates, from, to, cancellationToken))
            .Where(a => existingGroupIds.Contains(a.AttendanceGroupId))
            .GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeAssignment>)g.ToList());
        var employees = await _employees.GetListByIdsAsync(candidates, cancellationToken: cancellationToken);

        var windows = new List<EmployeeScheduleWindow>();
        foreach (var employee in employees)
        {
            // 状态改成离职但没同步填离职日时无法靠 LeaveDate 收窄窗口终点，必须整体剔除，否则会被当成还在职
            if (!employee.LeaveDate.HasValue && employee.Status != EmployeeStatus.Active) continue;

            var counting = assignmentsByEmployee.GetValueOrDefault(employee.Id) ?? Array.Empty<EmployeeAssignment>();
            // 默认组兜底：没有算数分配的员工，只要默认组那一行还在且本人还在职，就仍由默认组管辖，窗口是整段区间
            if (counting.Count == 0 && !(hasDefaultFallback && employee.Status == EmployeeStatus.Active)) continue;

            var windowFrom = from;
            if (!hasDefaultFallback && counting.Count > 0)
            {
                var earliestEffective = counting.Min(a => a.EffectiveDate);
                if (earliestEffective > from) windowFrom = earliestEffective;
            }

            var windowTo = to;
            if (employee.LeaveDate.HasValue && employee.LeaveDate.Value < windowTo) windowTo = employee.LeaveDate.Value;
            if (!hasDefaultFallback && counting.Count > 0 && counting.All(a => a.ExpiryDate.HasValue))
            {
                var latestExpiry = counting.Max(a => a.ExpiryDate!.Value);
                if (latestExpiry < windowTo) windowTo = latestExpiry;
            }

            if (windowFrom > windowTo) continue;
            windows.Add(new EmployeeScheduleWindow(employee.Id, windowFrom, windowTo));
        }
        return windows;
    }

    /// <summary>配置变更后重排的区间上界，相对 <paramref name="today"/> 计算。地平线之外可能已有排班行（手工生成到更远，
    /// 或地平线被调小），只排到地平线会把那段按旧规则生成的行原样留着，所以取地平线与「这批人现有排班最远伸到哪天」的较晚者——
    /// 这里要的是最远值本身，不是「人人至少覆盖到哪天」，个别人还没有排班行不该把上界拉回地平线。
    /// 上界仍受单次生成的区间上限约束（cap 以 today 为基准），调用方若把 from 回溯到 today 之前，需要另行钳制 to - from 不超过该上限，
    /// 否则会撞 ScheduleRangeTooLarge。</summary>
    public virtual async Task<DateOnly> GetRegenerationEndAsync(DateOnly today, CancellationToken cancellationToken = default)
    {
        var horizonEnd = today.AddMonths(await _settingProvider.GetAsync<int>(AttendanceSettings.ScheduleHorizonMonths));
        var expected = (await GetHorizonWindowsAsync(today, horizonEnd, cancellationToken)).Select(w => w.EmployeeId).ToList();
        var maxScheduled = expected.Count == 0 ? null : await _schedules.GetMaxScheduledDateAsync(expected, cancellationToken);

        var end = maxScheduled.HasValue && maxScheduled.Value > horizonEnd ? maxScheduled.Value : horizonEnd;
        var cap = today.AddDays(AttendanceConsts.MaxScheduleRangeDays);
        return end > cap ? cap : end;
    }

    public virtual async Task<Guid?> GetDefaultGroupIdAsync()
    {
        var defaultGroup = await _settingProvider.GetOrNullAsync(AttendanceSettings.DefaultAttendanceGroupId);
        return Guid.TryParse(defaultGroup, out var gid) ? gid : null;
    }

    /// <summary><paramref name="employeeIds"/> 非空时只在该集合内找，供单人视图等已经知道目标是谁的调用方省掉全员扫描。</summary>
    public virtual async Task<List<Guid>> GetScheduledEmployeeIdsAsync(DateOnly from, DateOnly to, Guid? defaultGroupId, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var assigned = await _assignments.GetEmployeeIdsActiveInRangeAsync(from, to, employeeIds);
        if (!defaultGroupId.HasValue) return assigned.Distinct().ToList();
        var actives = (await _employees.GetActiveListAsync()).Select(e => e.Id);
        if (employeeIds != null) actives = actives.Intersect(employeeIds);
        return assigned.Union(actives).Distinct().ToList();
    }
}
