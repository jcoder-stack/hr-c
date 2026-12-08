using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Punch;

/// <summary>某人某个本地日的排班与打卡。<see cref="Punches"/> 是当天全部未作废的卡；<see cref="Unscheduled"/> 是其中没排上班的那几张，非空即需核对。</summary>
public sealed record EmployeePunchDay(
    DateOnly Date, Guid EmployeeId, string? EmployeeName, string? WeComAccount, string? Departments,
    EmployeeDaySchedule? Schedule, string? GroupName, string? ShiftName,
    IReadOnlyList<DateTime> Punches, IReadOnlyList<DateTime> Unscheduled)
{
    public bool NeedsCheck => Unscheduled.Count > 0;
}

/// <summary>某天某考勤组的人数；<see cref="NoSchedule"/> 为真时是当天没有排班行却打了卡的人。</summary>
public sealed record GroupDayCount(DateOnly Date, Guid? AttendanceGroupId, string? GroupName, bool NoSchedule, int Working, int Off, int Punched, int NeedsCheck);

/// <param name="Days">选定日期上有排班行或有打卡的每个人，按日期、部门、姓名排好；时间均为租户本地。</param>
public sealed record UnscheduledPunchReport(IReadOnlyList<DateOnly> Dates, IReadOnlyList<EmployeePunchDay> Days, IReadOnlyList<GroupDayCount> Groups);

/// <summary>没排上班却打卡的人天：取卡、排班与配对在这里，判定见 <see cref="OffSchedulePunches"/>。作废的卡一律不算；已算出加班的天不算；
/// 离职后的天不算（回来办手续打的卡不该让 HR 去给已离职的人排班）。</summary>
public class UnscheduledPunchFinder : ITransientDependency
{
    private readonly IPunchRecordRepository _punches;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionEffectResolver _effects;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IShiftRepository _shifts;
    private readonly IMakeupRequestRepository _makeups;
    private readonly MakeupCutoffCalendar _cutoffs;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IAttendanceDayRepository _days;

    public UnscheduledPunchFinder(IPunchRecordRepository punches, IEmployeeDayScheduleRepository schedules, ICorrectionRepository corrections, CorrectionEffectResolver effects,
        IEmployeeRepository employees, IDepartmentRepository departments, IAttendanceGroupRepository groups, IShiftRepository shifts,
        IMakeupRequestRepository makeups, MakeupCutoffCalendar cutoffs, ITenantTimeZoneProvider tenantTimeZone, IAttendanceDayRepository days)
    {
        _days = days;
        _punches = punches; _schedules = schedules; _corrections = corrections; _effects = effects;
        _employees = employees; _departments = departments; _groups = groups; _shifts = shifts; _makeups = makeups; _cutoffs = cutoffs; _tenantTimeZone = tenantTimeZone;
    }

    /// <param name="dates">已去重、升序。</param>
    /// <param name="employeeIds">只看这些人；与 <paramref name="departmentId"/> 同时给时取交集。</param>
    // 只读：一个月全员的卡与排班有几万行，交给 EF 跟踪的话请求结束时 UoW 要对它们做 DetectChanges
    [DisableEntityChangeTracking]
    public virtual async Task<UnscheduledPunchReport> FindAsync(IReadOnlyList<DateOnly> dates, Guid? departmentId, IReadOnlyCollection<Guid>? employeeIds = null, bool withDisplayNames = true)
    {
        var tz = await _tenantTimeZone.GetAsync();
        var scope = departmentId is { } id
            ? await DepartmentScope.ResolveEmployeeIdsAsync(_departments, _employees, id, includeSub: true)
            : null;
        if (employeeIds != null) scope = scope == null ? employeeIds.ToList() : scope.Intersect(employeeIds).ToList();

        var punches = new List<PunchRecord>();
        var schedules = new List<EmployeeDaySchedule>();
        var corrections = new List<AttendanceCorrection>();
        var makeups = new List<MakeupRequest>();
        var expiredMakeups = new HashSet<Guid>();
        var overtimeDays = new HashSet<(Guid EmployeeId, DateOnly Date)>();
        // 日期可以零散到一年两头，按连续段分别取，免得把中间不要的几个月整段拉回来；排班前后各多一天是为了跨零点夜班的窗口，
        // 打卡多取前一天是为了配出头一天的夜班尾卡，多取后一天是为了收末一天休息日夜班零点后的卡
        foreach (var (from, to) in ContiguousRuns(dates))
        {
            var runPunches = await _punches.GetListAsync(null, LocalTime.ToUtc(from.AddDays(-1), TimeSpan.Zero, tz), LocalTime.ToUtc(to.AddDays(2), TimeSpan.Zero, tz), scope);
            punches.AddRange(runPunches);
            var scheduled = await _schedules.GetEmployeeIdsWithScheduleAsync(from, to, scope);
            var ids = scheduled.Union(runPunches.Select(p => p.EmployeeId)).ToList();
            schedules.AddRange(await _schedules.GetListByEmployeesAsync(ids, from.AddDays(-1), to.AddDays(1)));
            corrections.AddRange(await _corrections.GetListInRangeAsync(from.AddDays(-1), to.AddDays(1), activeOnly: true));
            // 补卡日期与补卡时间可能差一天（夜班次日下班卡），与核算一样多取；补卡的方向、未通过与超期决定哪些卡参与配对
            var runMakeups = await _makeups.GetListAsync(null, from.AddDays(-2), to.AddDays(1), null, runPunches.Select(p => p.EmployeeId).Distinct().ToList());
            makeups.AddRange(runMakeups);
            overtimeDays.UnionWith((await _days.GetOvertimeDaysAsync(from, to, scope)).Select(d => (d.EmployeeId, d.Date)));
            var cutoffs = await _cutoffs.BuildAsync(from, to);
            // 补卡按分钟对卡，只能对本人的卡：别人同一分钟的补卡不该剔掉这个人的真卡
            if (cutoffs.IsEnabled)
            {
                var punchesOf = runPunches.ToLookup(p => p.EmployeeId);
                foreach (var byEmployee in runMakeups.Where(m => m.Status == ImportedRequestStatus.Approved).GroupBy(m => m.EmployeeId))
                    expiredMakeups.UnionWith(ExpiredMakeupFilter.Resolve(byEmployee.ToList(), punchesOf[byEmployee.Key].ToList(), cutoffs.CutoffUtcFor));
            }
        }
        schedules = schedules.DistinctBy(s => s.Id).ToList();

        var voided = new HashSet<Guid>();
        var puncherIds = punches.Select(p => p.EmployeeId).ToHashSet();
        foreach (var byEmployee in corrections.DistinctBy(c => c.Id).Where(c => puncherIds.Contains(c.EmployeeId)).GroupBy(c => c.EmployeeId))
            voided.UnionWith((await _effects.ResolveAsync(byEmployee.Key, byEmployee.ToList())).VoidedPunchIds);

        var dateSet = dates.ToHashSet();
        var shifts = (await _shifts.GetListByIdsAsync(schedules.Where(s => s.Kind == DayKind.ScheduledWorkday && s.ShiftId.HasValue).Select(s => s.ShiftId!.Value).Distinct().ToList()))
            .ToDictionary(s => s.Id);
        var makeupSides = makeups.Where(m => m.CreatedPunchRecordId.HasValue && m.PunchType.HasValue)
            .GroupBy(m => m.CreatedPunchRecordId!.Value).ToDictionary(g => g.Key, g => g.First().PunchType!.Value);
        var minutesOf = makeups.GroupBy(m => m.EmployeeId).ToDictionary(g => g.Key, g => MakeupMinutes.From(g));
        Func<PunchRecord, bool> DroppedFor(Guid employeeId) => PunchPairingFacts.Dropper(voided, expiredMakeups, minutesOf.GetValueOrDefault(employeeId) ?? MakeupMinutes.None);
        var owners = PairOwners(punches, makeupSides, DroppedFor, schedules, shifts, dates[0].AddDays(-1), tz);
        var valid = punches.Where(p => !voided.Contains(p.Id)).ToList();
        var offScheduleByEmployee = valid.GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g
            .Select(p => new OffSchedulePunch(p.PunchTimeUtc, LocalTime.ToLocalDate(p.PunchTimeUtc, tz), owners.TryGetValue(p.Id, out var owner) ? owner : null)).ToList());
        var punchesByDay = valid
            .GroupBy(p => (p.EmployeeId, Date: LocalTime.ToLocalDate(p.PunchTimeUtc, tz)))
            .Where(g => dateSet.Contains(g.Key.Date))
            .ToDictionary(g => g.Key, g => g.Select(p => p.PunchTimeUtc).Order().ToList());
        var schedulesByEmployee = schedules.GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        var rowsOnDates = schedules.Where(s => dateSet.Contains(s.Date)).ToDictionary(s => (s.EmployeeId, s.Date));

        var keys = rowsOnDates.Keys.Union(punchesByDay.Keys).ToList();
        // 只数天数的调用方用不上姓名、部门和组名，不为它们多查三张表
        // 任职区间存在员工行的 JSON 列里，只数天数时也要取员工判离职，只是不带账号等明细
        var employees = (await _employees.GetListByIdsAsync(keys.Select(k => k.EmployeeId).Distinct().ToList(), includeDetails: withDisplayNames)).ToDictionary(e => e.Id);
        var departments = withDisplayNames ? (await _departments.GetListAsync()).ToDictionary(d => d.Id) : new Dictionary<Guid, Department>();
        var groups = withDisplayNames
            ? (await _groups.GetListByIdsAsync(rowsOnDates.Values.Where(s => s.AttendanceGroupId.HasValue).Select(s => s.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(g => g.Id)
            : new Dictionary<Guid, AttendanceGroup>();
        var days = keys.Select(key =>
            {
                var person = employees.GetValueOrDefault(key.EmployeeId);
                var employee = withDisplayNames ? person : null;
                var row = rowsOnDates.GetValueOrDefault(key);
                var dayPunches = punchesByDay.GetValueOrDefault(key) ?? new List<DateTime>();
                // 休息日已按打卡算出了加班，这天的卡由加班明细核对，不再当没排班有打卡列一遍；离职后的天同样不列
                var unscheduled = overtimeDays.Contains(key) || person?.HasLeftBy(key.Date) == true
                    ? Array.Empty<DateTime>()
                    : Unscheduled(key.Date, row, schedulesByEmployee.GetValueOrDefault(key.EmployeeId), offScheduleByEmployee.GetValueOrDefault(key.EmployeeId));
                return new EmployeePunchDay(key.Date, key.EmployeeId, employee?.Name, employee?.FindExternalId(ExternalIdProvider.WeCom),
                    employee != null ? DepartmentPathText.Join(employee, departments) : null,
                    row, row?.AttendanceGroupId is { } g ? groups.GetValueOrDefault(g)?.AsOf(key.Date).Name : null,
                    row is { Kind: DayKind.ScheduledWorkday, ShiftId: { } shiftId } ? shifts.GetValueOrDefault(shiftId)?.AsOf(key.Date).Name : null,
                    dayPunches.Select(p => LocalTime.ToLocal(p, tz)).ToList(), unscheduled.Select(p => LocalTime.ToLocal(p, tz)).ToList());
            })
            .OrderBy(d => d.Date).ThenBy(d => d.Departments ?? "", StringComparer.Ordinal).ThenBy(d => d.EmployeeName ?? "", StringComparer.Ordinal)
            .ToList();
        return new UnscheduledPunchReport(dates, days, CountByGroup(dates, days));
    }

    private static IReadOnlyList<DateTime> Unscheduled(DateOnly date, EmployeeDaySchedule? row, List<EmployeeDaySchedule>? rows, List<OffSchedulePunch>? punches)
    {
        if (punches == null) return Array.Empty<DateTime>();
        var workdays = (rows ?? new List<EmployeeDaySchedule>()).Where(s => s.Kind == DayKind.ScheduledWorkday).ToList();
        var nextStart = workdays.FirstOrDefault(s => s.Date == date.AddDays(1))?.WindowStartUtc;
        return OffSchedulePunches.Assign(date, row?.Kind == DayKind.ScheduledWorkday, punches, workdays.Select(s => (s.WindowStartUtc, s.WindowEndUtc)).ToList(), nextStart);
    }

    /// <summary>按人按实际打卡配对，每张配上对的卡所在卡对的归属日。</summary>
    private static Dictionary<Guid, DateOnly> PairOwners(List<PunchRecord> punches, IReadOnlyDictionary<Guid, PunchType> makeupSides, Func<Guid, Func<PunchRecord, bool>> droppedFor,
        List<EmployeeDaySchedule> schedules, Dictionary<Guid, Shift> shifts, DateOnly periodFrom, TimeZoneInfo tz)
    {
        var owners = new Dictionary<Guid, DateOnly>();
        var daysByEmployee = schedules.GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key,
            g => g.Select(s => (s, s.ShiftId is { } id ? shifts.GetValueOrDefault(id) : null)).ToList());
        foreach (var byEmployee in punches.GroupBy(p => p.EmployeeId))
        {
            var employeePunches = byEmployee.ToList();
            var paired = PunchPairingFacts.Pair(employeePunches, daysByEmployee.GetValueOrDefault(byEmployee.Key) ?? new List<(EmployeeDaySchedule, Shift?)>(),
                makeupSides, droppedFor(byEmployee.Key), tz, periodFrom);
            foreach (var pair in paired.Pairs)
                foreach (var card in new[] { pair.In, pair.Out })
                    owners[Guid.Parse(card.Key)] = pair.Owner;
        }
        return owners;
    }

    private static List<GroupDayCount> CountByGroup(IReadOnlyList<DateOnly> dates, List<EmployeePunchDay> days)
    {
        var result = new List<GroupDayCount>();
        foreach (var date in dates)
        {
            var onDate = days.Where(d => d.Date == date).ToList();
            result.AddRange(onDate.Where(d => d.Schedule != null)
                .GroupBy(d => d.Schedule!.AttendanceGroupId)
                .Select(g => new GroupDayCount(date, g.Key, g.First().GroupName, false,
                    g.Count(d => d.Schedule!.Kind == DayKind.ScheduledWorkday), g.Count(d => d.Schedule!.Kind != DayKind.ScheduledWorkday),
                    g.Count(d => d.Punches.Count > 0), g.Count(d => d.NeedsCheck)))
                .OrderBy(c => c.GroupName ?? "", StringComparer.Ordinal));
            var unscheduled = onDate.Where(d => d.Schedule == null).ToList();
            result.Add(new GroupDayCount(date, null, null, true, 0, 0, unscheduled.Count, unscheduled.Count(d => d.NeedsCheck)));
        }
        return result;
    }

    private static IEnumerable<(DateOnly From, DateOnly To)> ContiguousRuns(IReadOnlyList<DateOnly> dates)
    {
        var i = 0;
        while (i < dates.Count)
        {
            var j = i;
            while (j + 1 < dates.Count && dates[j + 1] == dates[j].AddDays(1)) j++;
            yield return (dates[i], dates[j]);
            i = j + 1;
        }
    }
}
