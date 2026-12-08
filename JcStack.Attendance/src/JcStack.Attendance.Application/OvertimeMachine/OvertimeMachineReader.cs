using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>一名员工在区间内的弹性时长；<see cref="Days"/> 只有有卡的天，<see cref="DepartmentLevels"/> 是主部门从一级部门起的各级名称。</summary>
public sealed record OvertimeMachineEmployeeDays(Employee Employee, string? DepartmentName, IReadOnlyList<string> DepartmentLevels, Guid? AttendanceGroupId, string? AttendanceGroupName,
    bool HasRule, IReadOnlyList<MachineDay> Days, IReadOnlyDictionary<Guid, string> GroupNames)
{
    public string? GroupNameOf(MachineDay day) => day.GroupId is { } id ? GroupNames.GetValueOrDefault(id) : null;
}

/// <summary>按卡、排班、规则现算弹性时长，统计页、个人页与导出共用；一次批量取数，不按人查库。</summary>
public class OvertimeMachineReader : ITransientDependency
{
    public const int MaxDays = 366;

    private readonly IOvertimeMachinePersonRepository _people;
    private readonly IOvertimeMachinePunchRepository _punches;
    private readonly IOvertimeMachineRuleRepository _rules;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceGroupRepository _groups;
    private readonly ScheduleManager _scheduleManager;

    public OvertimeMachineReader(IOvertimeMachinePersonRepository people, IOvertimeMachinePunchRepository punches, IOvertimeMachineRuleRepository rules,
        IEmployeeRepository employees, IDepartmentRepository departments, IEmployeeDayScheduleRepository schedules, IAttendanceGroupRepository groups, ScheduleManager scheduleManager)
    {
        _people = people; _punches = punches; _rules = rules; _employees = employees;
        _departments = departments; _schedules = schedules; _groups = groups; _scheduleManager = scheduleManager;
    }

    /// <summary>区间内有加班卡的全部员工。</summary>
    public virtual async Task<List<OvertimeMachineEmployeeDays>> ReadAsync(DateOnly from, DateOnly to)
    {
        CheckRange(from, to);
        var cards = await ReadCardsAsync(await _people.GetListAsync(assigned: true), from, to);
        return (await BuildAsync(cards.Keys.ToList(), cards, from, to)).Where(e => e.Days.Count > 0).ToList();
    }

    /// <summary>没有卡也返回，用来说明这个人有没有规则。</summary>
    public virtual async Task<OvertimeMachineEmployeeDays> ReadEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to)
    {
        CheckRange(from, to);
        await _employees.GetAsync(employeeId);
        var people = (await _people.GetListAsync(assigned: true)).Where(p => p.EmployeeId == employeeId).ToList();
        return (await BuildAsync(new[] { employeeId }, await ReadCardsAsync(people, from, to), from, to)).Single();
    }

    /// <summary>每人当月的目标时长。入职前、离职后没有排班行，那些天按本人所在考勤组的规律认工作日；折算不出来的人不返回。</summary>
    public virtual async Task<Dictionary<Guid, OvertimeMachineTarget>> ReadTargetsAsync(IReadOnlyCollection<Employee> employees, DateOnly anyDateOfMonth, decimal monthlyHours)
    {
        var first = new DateOnly(anyDateOfMonth.Year, anyDateOfMonth.Month, 1);
        var dates = Enumerable.Range(0, DateTime.DaysInMonth(first.Year, first.Month)).Select(first.AddDays).ToList();
        var partialIds = employees.Where(e => !dates.All(e.IsActiveOn)).Select(e => e.Id).ToList();
        var outside = await _scheduleManager.ResolveKindsOutsideEmploymentAsync(partialIds, dates[0], dates[^1]);
        var schedules = (await _schedules.GetListByEmployeesAsync(partialIds, dates[0], dates[^1])).ToLookup(s => s.EmployeeId);

        var targets = new Dictionary<Guid, OvertimeMachineTarget>();
        foreach (var employee in employees)
        {
            if (dates.All(employee.IsActiveOn))
            {
                targets[employee.Id] = new OvertimeMachineTarget(monthlyHours, null);
                continue;
            }
            var own = schedules[employee.Id].ToDictionary(s => s.Date, s => s.Kind);
            var other = outside.TryGetValue(employee.Id, out var kinds) ? kinds.ToDictionary(k => k.Date, k => k.Kind) : new Dictionary<DateOnly, DayKind>();
            var workdays = OvertimeMachineTarget.CountWorkdays(dates.Select(d =>
            {
                var employed = employee.IsActiveOn(d);
                return (employed, (employed ? own : other).TryGetValue(d, out var kind) ? kind : (DayKind?)null);
            }));
            if (workdays != null) targets[employee.Id] = new OvertimeMachineTarget(monthlyHours, workdays);
        }
        return targets;
    }

    /// <summary>每人当月在职期间已过的工作日与全部工作日；不在职的日子不计入两边，不用读考勤组规律。无从计数的人不返回。</summary>
    public virtual async Task<Dictionary<Guid, OvertimeMachineProgress>> ReadProgressAsync(IReadOnlyCollection<Employee> employees, DateOnly anyDateOfMonth, DateOnly lastElapsed)
    {
        var progress = new Dictionary<Guid, OvertimeMachineProgress>();
        if (employees.Count == 0) return progress;
        var first = new DateOnly(anyDateOfMonth.Year, anyDateOfMonth.Month, 1);
        var dates = Enumerable.Range(0, DateTime.DaysInMonth(first.Year, first.Month)).Select(first.AddDays).ToList();
        var schedules = (await _schedules.GetListByEmployeesAsync(employees.Select(e => e.Id).ToList(), dates[0], dates[^1])).ToLookup(s => s.EmployeeId);

        foreach (var employee in employees)
        {
            var own = schedules[employee.Id].ToDictionary(s => s.Date, s => s.Kind);
            var counted = OvertimeMachineTrend.CountProgress(dates.Select(d => (d, employee.IsActiveOn(d), own.TryGetValue(d, out var kind) ? kind : (DayKind?)null)), lastElapsed);
            if (counted != null) progress[employee.Id] = counted;
        }
        return progress;
    }

    private static void CheckRange(DateOnly from, DateOnly to)
    {
        // 漏传日期会绑定成最小值；两端各要多读一天，也不能取到日期的边界
        if (from == DateOnly.MinValue || to == DateOnly.MaxValue || to < from || to.DayNumber - from.DayNumber + 1 > MaxDays)
            throw new BusinessException(AttendanceErrorCodes.OvertimeMachineRangeInvalid).WithData("Days", MaxDays);
    }

    private async Task<Dictionary<Guid, List<(DateOnly Date, int MinuteOfDay)>>> ReadCardsAsync(IReadOnlyCollection<OvertimeMachinePerson> people, DateOnly from, DateOnly to)
    {
        var employeeOf = people.ToDictionary(p => p.Id, p => p.EmployeeId!.Value);
        // 次日凌晨的卡可能归到区间最后一天
        return (await _punches.GetListAsync(employeeOf.Keys, from, to.AddDays(1)))
            .GroupBy(p => employeeOf[p.PersonId])
            .ToDictionary(g => g.Key, g => g.Select(p => (p.Date, p.MinuteOfDay)).ToList());
    }

    private async Task<List<OvertimeMachineEmployeeDays>> BuildAsync(IReadOnlyCollection<Guid> employeeIds,
        IReadOnlyDictionary<Guid, List<(DateOnly Date, int MinuteOfDay)>> cards, DateOnly from, DateOnly to)
    {
        if (employeeIds.Count == 0) return new List<OvertimeMachineEmployeeDays>();

        var employees = await _employees.GetListByIdsAsync(employeeIds, includeDetails: true);
        var schedules = (await _schedules.GetListByEmployeesAsync(employeeIds, from.AddDays(-1), to.AddDays(1))).ToLookup(s => s.EmployeeId);
        var rules = (await _rules.GetListAsync()).ToLookup(r => r.AttendanceGroupId);
        var groupIds = schedules.SelectMany(g => g).Where(s => s.AttendanceGroupId != null).Select(s => s.AttendanceGroupId!.Value).Distinct().ToList();
        var groupNames = (await _groups.GetListByIdsAsync(groupIds)).ToDictionary(g => g.Id, g => g.Name);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);

        return employees.Select(employee =>
        {
            var byDate = schedules[employee.Id].ToDictionary(s => s.Date);
            MachineDayContext ContextOf(DateOnly date)
            {
                var schedule = byDate.GetValueOrDefault(date);
                var groupId = schedule?.AttendanceGroupId;
                return new MachineDayContext(schedule != null, schedule?.Kind == DayKind.ScheduledWorkday, groupId,
                    groupId is { } id ? OvertimeMachineRule.EffectiveOn(rules[id], date) : null, employee.IsActiveOn(date));
            }

            var inRange = byDate.Values.Where(s => s.Date >= from && s.Date <= to && s.AttendanceGroupId != null).ToList();
            var lastGroupId = inRange.MaxBy(s => s.Date)?.AttendanceGroupId;
            var days = cards.TryGetValue(employee.Id, out var own)
                ? OvertimeMachineCalculator.Calculate(own, ContextOf).Where(d => d.Date >= from && d.Date <= to).ToList()
                : new List<MachineDay>();
            var departmentPath = MainDepartmentPath(employee, departments);
            return new OvertimeMachineEmployeeDays(employee, DepartmentPathText.Join(new[] { departmentPath }), DepartmentPathText.Segments(departmentPath), lastGroupId,
                lastGroupId is { } g ? groupNames.GetValueOrDefault(g) : null,
                inRange.Any(s => ContextOf(s.Date).Rule != null), days, groupNames);
        }).ToList();
    }

    private static IReadOnlyList<string> MainDepartmentPath(Employee employee, IReadOnlyDictionary<Guid, Department> departments)
    {
        var ids = employee.DepartmentIdsInOrder();
        return ids.Count == 0 ? Array.Empty<string>() : DepartmentPathText.Path(ids[0], departments);
    }
}
