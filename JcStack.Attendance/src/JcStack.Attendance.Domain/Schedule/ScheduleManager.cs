using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.Logging;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;
using Volo.Abp;

namespace JcStack.Attendance.Schedule;

public sealed record GenerateResult(int EmployeesProcessed, int DaysWritten, int DaysChanged, int DaysRemoved, int DaysSkipped,
    IReadOnlyList<int> EmptyDefaultCalendarYears);

/// <summary>排班的解析、生成与配置探针。「谁在什么区间该有排班行」与缺口/重排上界在 <see cref="ScheduleHorizonManager"/>。</summary>
public class ScheduleManager : DomainService
{
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IScheduleOverrideRepository _overrides;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IShiftRepository _shifts;
    private readonly IHolidayCalendarRepository _calendars;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IEmployeeRepository _employees;
    private readonly ISettingProvider _settingProvider;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly ScheduleHorizonManager _horizon;
    private readonly ShiftMatchEvidenceLoader _matchEvidence;
    private readonly IScheduleGenerationLock _generationLock;

    public ScheduleManager(IEmployeeAssignmentRepository assignments, IScheduleOverrideRepository overrides, IAttendanceGroupRepository groups, IShiftRepository shifts,
        IHolidayCalendarRepository calendars, IEmployeeDayScheduleRepository schedules, IEmployeeRepository employees, ISettingProvider settingProvider,
        ITenantTimeZoneProvider tenantTimeZone, IClosedPeriodGuard closedPeriods, ScheduleHorizonManager horizon, ShiftMatchEvidenceLoader matchEvidence, IScheduleGenerationLock generationLock)
    {
        _generationLock = generationLock;
        _matchEvidence = matchEvidence;
        _closedPeriods = closedPeriods;
        _horizon = horizon;
        _assignments = assignments;
        _overrides = overrides;
        _groups = groups;
        _shifts = shifts;
        _calendars = calendars;
        _schedules = schedules;
        _employees = employees;
        _settingProvider = settingProvider;
        _tenantTimeZone = tenantTimeZone;
    }

    public virtual async Task<GenerateResult> GenerateAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to)
    {
        if (to < from || to.DayNumber - from.DayNumber > AttendanceConsts.MaxScheduleRangeDays)
            throw new BusinessException(AttendanceErrorCodes.ScheduleRangeTooLarge).WithData("From", from).WithData("To", to);

        var (contextFrom, contextTo) = WithNeighbors(from, to);
        var closed = await _closedPeriods.GetClosedRangesAsync(contextFrom, contextTo);
        var ctx = await LoadContextAsync(contextFrom, contextTo);
        var targets = employeeIds?.ToList() ?? await _horizon.GetScheduledEmployeeIdsAsync(from, to, ctx.DefaultGroupId);
        var assignmentsByEmp = (await _assignments.GetListByEmployeesInRangeAsync(targets, contextFrom, contextTo))
            .GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeAssignment>)g.ToList());
        var empOverrides = (await _overrides.GetListInRangeAsync(targets, contextFrom, contextTo))
            .Where(o => o.Scope == ScheduleOverrideScope.Employee)
            .GroupBy(o => o.TargetId).ToDictionary(g => g.Key, g => (IReadOnlyList<ScheduleOverride>)g.ToList());
        await EnsureShiftsLoadedAsync(ctx, empOverrides.Values.SelectMany(x => x));
        // 下面按读到的现有行决定插入还是更新，这一段必须与同一批人的其他生成互斥；取锁放在读行之前，等锁期间对手提交的行才看得见
        await _generationLock.AcquireAsync(targets);
        var existingAll = (await _schedules.GetListByEmployeesAsync(targets, contextFrom, contextTo))
            .GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.ToDictionary(s => s.Date));
        var employeesById = (await _employees.GetListByIdsAsync(targets)).ToDictionary(e => e.Id);
        var evidence = await LoadMatchEvidenceAsync(ctx, targets, assignmentsByEmp, from, to);

        int written = 0, changed = 0, removed = 0, skipped = 0;
        foreach (var employeeId in targets)
        {
            var employee = employeesById.GetValueOrDefault(employeeId);
            var existing = existingAll.GetValueOrDefault(employeeId) ?? new Dictionary<DateOnly, EmployeeDaySchedule>();
            var assignments = assignmentsByEmp.GetValueOrDefault(employeeId) ?? Array.Empty<EmployeeAssignment>();
            var overrides = empOverrides.GetValueOrDefault(employeeId) ?? Array.Empty<ScheduleOverride>();

            var days = ResolveDays(employeeId, from, to, ctx, employee, assignments, overrides, evidence.GetValueOrDefault(employeeId), closed, (date, ex) =>
            {
                if (ex is BusinessException business)
                    // 单日配置错误（如休息日覆盖为工作日却未指定班次）只跳过该日并保留既有行，不让整批生成失败
                    Logger.LogWarning("Schedule for employee {EmployeeId} on {Date} skipped: {Code}", employeeId, date, business.Code);
                else
                    // 非 BusinessException 意味着数据已被非领域路径写坏（如空基准日）；坏配置不该写成排班行，
                    // 但也不该让同批其余几百人一起失败——按天跳过、保留既有行，并留痕方便定位
                    Logger.LogWarning(ex, "Schedule for employee {EmployeeId} on {Date} skipped: data could not be resolved", employeeId, date);
            });
            skipped += days.Count(d => d.Skipped && !d.Neighbor);

            foreach (var day in days)
            {
                // 跳过的日保留既有行，不删：这天是「算不出来」（封账定格、或配置坏了解析失败），不是「不该有」——
                // 拿一个坏配置去抹掉一条合法历史，代价比留一行过期数据大。这与「排班行确实没了就清掉孤儿日结果」的不对称是有意的：
                // 那边事实明确，这边事实未知。解析失败的天由 ProbeConfigurationAsync 报到配置异常页，不是静默丢弃
                if (day.Skipped) continue;
                existing.TryGetValue(day.Date, out var row);
                if (day.Neighbor)
                {
                    // 邻日只是裁剪上下文，不属于调用方要重排的区间：被裁到才回写，既不新增也不删除
                    if (day.Decision != null && row != null && row.Apply(day.Decision)) { await _schedules.UpdateAsync(row); changed++; }
                    continue;
                }
                if (day.Decision == null)
                {
                    if (row != null) { await _schedules.DeleteAsync(row); removed++; }
                    continue;
                }
                if (row == null)
                {
                    await _schedules.InsertAsync(new EmployeeDaySchedule(GuidGenerator.Create(), CurrentTenant.Id, employeeId, day.Date, day.Decision));
                    written++; changed++;
                }
                else
                {
                    written++;
                    if (row.Apply(day.Decision)) { await _schedules.UpdateAsync(row); changed++; }
                }
            }
        }
        return new GenerateResult(targets.Count, written, changed, removed, skipped, EmptyDefaultCalendarYears(ctx, from, to));
    }

    /// <summary>干跑一批覆盖：把拟写入的覆盖当作内存对象并进解析，逐人逐日与现有排班行比对，一行都不写。
    /// 与 <see cref="GenerateAsync"/> 走同一段 <see cref="ResolveDays"/>，预览说会改的就是写入后重排真会改的。
    /// 员工范围只看这些人；组范围按全员解析（与组覆盖写入后的全员重排同一批人），只留解析或现有行落在目标组的那些天。</summary>
    public virtual async Task<List<OverridePreviewDay>> PreviewOverridesAsync(ScheduleOverrideScope scope, IReadOnlyCollection<Guid> targets,
        DateOnly from, DateOnly to, ScheduleOverrideKind kind, Guid? shiftId)
    {
        if (to < from || to.DayNumber - from.DayNumber > AttendanceConsts.MaxScheduleRangeDays)
            throw new BusinessException(AttendanceErrorCodes.ScheduleRangeTooLarge).WithData("From", from).WithData("To", to);

        var targetSet = targets.ToHashSet();
        var planned = new List<ScheduleOverride>();
        foreach (var targetId in targetSet)
            for (var date = from; date <= to; date = date.AddDays(1))
                planned.Add(new ScheduleOverride(Guid.Empty, CurrentTenant.Id, scope, targetId, date, kind, shiftId, null));
        bool Replaced(ScheduleOverride o) => targetSet.Contains(o.TargetId) && o.Date >= from && o.Date <= to;

        var (contextFrom, contextTo) = WithNeighbors(from, to);
        var closed = await _closedPeriods.GetClosedRangesAsync(contextFrom, contextTo);
        var ctx = await LoadContextAsync(contextFrom, contextTo);
        if (scope == ScheduleOverrideScope.AttendanceGroup)
            ctx.GroupOverrides = ctx.GroupOverrides.Where(o => !Replaced(o)).Concat(planned).ToList();
        await EnsureShiftsLoadedAsync(ctx, planned);

        var employeeIds = scope == ScheduleOverrideScope.Employee ? targetSet.ToList() : await _horizon.GetScheduledEmployeeIdsAsync(from, to, ctx.DefaultGroupId);
        var assignmentsByEmp = (await _assignments.GetListByEmployeesInRangeAsync(employeeIds, contextFrom, contextTo))
            .GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeAssignment>)g.ToList());
        var storedEmpOverrides = (await _overrides.GetListInRangeAsync(employeeIds, contextFrom, contextTo))
            .Where(o => o.Scope == ScheduleOverrideScope.Employee);
        if (scope == ScheduleOverrideScope.Employee)
            storedEmpOverrides = storedEmpOverrides.Where(o => !Replaced(o)).Concat(planned);
        var empOverrides = storedEmpOverrides.GroupBy(o => o.TargetId).ToDictionary(g => g.Key, g => (IReadOnlyList<ScheduleOverride>)g.ToList());
        await EnsureShiftsLoadedAsync(ctx, empOverrides.Values.SelectMany(x => x));
        var existingRows = (await _schedules.GetListByEmployeesAsync(employeeIds, from, to)).ToDictionary(s => (s.EmployeeId, s.Date));
        var employeesById = (await _employees.GetListByIdsAsync(employeeIds)).ToDictionary(e => e.Id);
        var evidence = await LoadMatchEvidenceAsync(ctx, employeeIds, assignmentsByEmp, from, to);

        var result = new List<OverridePreviewDay>();
        foreach (var employeeId in employeeIds)
        {
            var assignments = assignmentsByEmp.GetValueOrDefault(employeeId) ?? Array.Empty<EmployeeAssignment>();
            var overrides = empOverrides.GetValueOrDefault(employeeId) ?? Array.Empty<ScheduleOverride>();
            // 解析失败的日子生成器会跳过并保留既有行，预览同样保留现状，但要标出来：HR 以为改了，其实写进去也不生效
            var unresolved = new HashSet<DateOnly>();
            var days = ResolveDays(employeeId, from, to, ctx, employeesById.GetValueOrDefault(employeeId), assignments, overrides, evidence.GetValueOrDefault(employeeId), closed, (date, _) => unresolved.Add(date));
            foreach (var day in days)
            {
                if (day.Neighbor) continue;
                existingRows.TryGetValue((employeeId, day.Date), out var row);
                if (scope == ScheduleOverrideScope.AttendanceGroup
                    && !(day.Decision is { } d && targetSet.Contains(d.AttendanceGroupId))
                    && !(row?.AttendanceGroupId is { } rowGroupId && targetSet.Contains(rowGroupId)))
                    continue;
                if (day.Skipped)
                {
                    result.Add(new OverridePreviewDay(employeeId, day.Date, row?.Kind, row?.ShiftId, row?.Kind, row?.ShiftId, false, closed.Covers(day.Date), unresolved.Contains(day.Date)));
                    continue;
                }
                // 只比类型与班次：覆盖成与现状相同时行上的「由谁决定」会变成覆盖，但这天上不上班、上哪个班都没变，不需要 HR 关心
                var changed = row?.Kind != day.Decision?.Kind || row?.ShiftId != day.Decision?.ShiftId;
                result.Add(new OverridePreviewDay(employeeId, day.Date, row?.Kind, row?.ShiftId, day.Decision?.Kind, day.Decision?.ShiftId, changed, false, false));
            }
        }
        return result;
    }

    /// <summary>逐日试解析，把解析不出来的那些天和错误码报回去，一行都不写。
    /// 生成器遇到单日配置错误会跳过那天并保留既有行，于是「配置改坏了但旧行还在」这种情况在库里看不出任何异常；
    /// 现算一遍是唯一能同时覆盖「从没生成过」和「旧行已过期」两种情形的办法。</summary>
    public virtual async Task<List<ScheduleConfigurationIssue>> ProbeConfigurationAsync(
        IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var issues = new List<ScheduleConfigurationIssue>();
        if (employeeIds.Count == 0) return issues;

        var (contextFrom, contextTo) = WithNeighbors(from, to);
        var closed = await _closedPeriods.GetClosedRangesAsync(contextFrom, contextTo);
        var ctx = await LoadContextAsync(contextFrom, contextTo);
        var assignmentsByEmp = (await _assignments.GetListByEmployeesInRangeAsync(employeeIds, contextFrom, contextTo, cancellationToken))
            .GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeAssignment>)g.ToList());
        var empOverrides = (await _overrides.GetListInRangeAsync(employeeIds, contextFrom, contextTo, cancellationToken))
            .Where(o => o.Scope == ScheduleOverrideScope.Employee)
            .GroupBy(o => o.TargetId).ToDictionary(g => g.Key, g => (IReadOnlyList<ScheduleOverride>)g.ToList());
        await EnsureShiftsLoadedAsync(ctx, empOverrides.Values.SelectMany(x => x));
        var employeesById = (await _employees.GetListByIdsAsync(employeeIds, cancellationToken: cancellationToken)).ToDictionary(e => e.Id);
        var existingRows = (await _schedules.GetListByEmployeesAsync(employeeIds, from, to, cancellationToken))
            .ToDictionary(s => (s.EmployeeId, s.Date));
        var evidence = await LoadMatchEvidenceAsync(ctx, employeeIds, assignmentsByEmp, from, to, cancellationToken);

        // 探针只读：ctx 在这之前已按整个区间把日历与班次装满，循环里不会再补；ScheduleGenerator.Resolve 只读入参，
        // 每名员工的解析互不相干，所以按人并行安全。GenerateAsync 不能照做——它在循环里写仓储，共享同一个工作单元
        // Logger 走的是基类的延迟解析，先在并行外取一次，免得多线程同时触发首次解析
        var logger = Logger;
        var perEmployee = new ConcurrentBag<(int Order, List<ScheduleConfigurationIssue> Issues)>();
        // 探针在导出请求与巡检作业里都会跑，只吃一半核心，留另一半给请求线程
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = cancellationToken };
        Parallel.ForEach(employeeIds.Select((id, index) => (Id: id, Index: index)), options, item =>
        {
            var (employeeId, order) = (item.Id, item.Index);
            var employeeIssues = new List<ScheduleConfigurationIssue>();
            perEmployee.Add((order, employeeIssues));
            var employee = employeesById.GetValueOrDefault(employeeId);
            var assignments = assignmentsByEmp.GetValueOrDefault(employeeId) ?? Array.Empty<EmployeeAssignment>();
            var overrides = empOverrides.GetValueOrDefault(employeeId) ?? Array.Empty<ScheduleOverride>();

            var days = ResolveDays(employeeId, from, to, ctx, employee, assignments, overrides, evidence.GetValueOrDefault(employeeId), closed, (date, ex) =>
            {
                if (ex is BusinessException business)
                {
                    employeeIssues.Add(new ScheduleConfigurationIssue(employeeId, date, business.Code ?? AttendanceErrorCodes.ScheduleConfigurationUnresolvable, FormatExceptionData(business.Data)));
                    return;
                }
                // 非 BusinessException 通常意味着数据已被非领域路径写坏（如绕过工厂方法直接写入的空基准日）；
                // 探针是诊断工具，比被诊断对象还脆弱就失去了意义，这里必须吞掉异常继续探测其余员工与日期，
                // 但异常本身是数据被写坏的信号，必须留痕方便定位
                logger.LogWarning(ex, "Schedule configuration probe failed to resolve employee {EmployeeId} on {Date}", employeeId, date);
                employeeIssues.Add(new ScheduleConfigurationIssue(employeeId, date, AttendanceErrorCodes.ScheduleConfigurationUnresolvable));
            });

            foreach (var day in days)
            {
                // 邻日只参与裁剪，本身不在被巡检的区间里
                if (day.Neighbor) continue;
                // 封账日与解析失败的日子，GenerateAsync 都会原样保留既有行；拿它们比对只会报一件重排做不到的事
                if (day.Skipped) continue;
                // 裁剪是解析本身的结果，与库里有没有旧行无关，所以排在「比对既有行」之前
                // 错误码本身已经把「与相邻日重叠」说完了，再给一个 Detail 只会在页面上多出一串没人读得懂的英文
                if (day.PunchWindowClipped)
                    employeeIssues.Add(new ScheduleConfigurationIssue(employeeId, day.Date, AttendanceErrorCodes.SchedulePunchWindowClipped));
                if (!existingRows.TryGetValue((employeeId, day.Date), out var row)) continue;
                // 配置改了不会自动重排：旧行还在，只是当前配置给出的答案已经不同（解析不出组时重排会直接删掉它），
                // 核算会一直用旧答案，库里看不出任何异常
                var diff = day.Decision == null ? "Changed=Removed" : row.DiffAgainst(day.Decision);
                if (diff is not null) employeeIssues.Add(new ScheduleConfigurationIssue(employeeId, day.Date, AttendanceErrorCodes.ScheduleStale, diff));
            }
        });

        // 按入参员工次序拼回来：调用方按（错误码, Detail）折叠连续日期，乱序会把同一根因散成好几行
        foreach (var (_, employeeIssues) in perEmployee.OrderBy(x => x.Order))
            issues.AddRange(employeeIssues);
        return issues;
    }

    // BusinessException.WithData 挂的是根因定位信息（如被删的班次 Id）；同一错误码可能同质地报出几十上百天，
    // 没有这串就只能回服务端日志才能查到具体是哪一处配置坏了。
    // 定位信息只该带「哪一处配置坏了」；员工与日期已经在行上，带进来会让同一根因逐日唯一、永远折不起来
    private static string? FormatExceptionData(System.Collections.IDictionary data)
    {
        if (data.Count == 0) return null;
        var parts = new List<string>();
        foreach (System.Collections.DictionaryEntry entry in data)
        {
            if (entry.Key is "Date" or "EmployeeId") continue;
            parts.Add($"{entry.Key}={entry.Value}");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>纠正预览用的干跑：把草稿并进匹配证据，按 <see cref="GenerateAsync"/> 同一段 <see cref="ResolveDays"/> 重新解析这名员工的排班（含邻日裁剪），一行都不写。
    /// 只返回区间内解析得出的天；封账与解析失败的天不在其中，调用方照旧用现有行。</summary>
    public virtual async Task<IReadOnlyDictionary<DateOnly, ScheduleDecision>> PreviewWithDraftAsync(MatchEvidenceDraft draft, DateOnly from, DateOnly to)
    {
        var employeeId = draft.EmployeeId;
        var (contextFrom, contextTo) = WithNeighbors(from, to);
        var closed = await _closedPeriods.GetClosedRangesAsync(contextFrom, contextTo);
        var ctx = await LoadContextAsync(contextFrom, contextTo);
        IReadOnlyList<EmployeeAssignment> assignments = await _assignments.GetListByEmployeesInRangeAsync(new[] { employeeId }, contextFrom, contextTo);
        var overrides = (await _overrides.GetListInRangeAsync(new[] { employeeId }, contextFrom, contextTo)).Where(o => o.Scope == ScheduleOverrideScope.Employee).ToList();
        await EnsureShiftsLoadedAsync(ctx, overrides);
        var employee = await _employees.FindAsync(employeeId);
        var evidence = NeedsMatchEvidence(assignments, ctx.DefaultGroupId, ctx.Groups, contextFrom, contextTo)
            ? await _matchEvidence.LoadAsync(draft, from, to)
            : null;
        return ResolveDays(employeeId, from, to, ctx, employee, assignments, overrides, evidence, closed, (_, _) => { })
            .Where(d => !d.Neighbor && !d.Skipped && d.Decision != null)
            .ToDictionary(d => d.Date, d => d.Decision!);
    }

    /// <summary>区间内员工不在职的日子（入职前、离职后、两段任职之间）及其按本人所在考勤组的规律各是什么日。
    /// 这些天没有排班行；用哪个组，取区间内离它最近的在职日所归的组（入职前取之后第一个在职日，其余取之前最后一个）。
    /// 区间内一天都不在职、或在职日解析不出组的人不返回。</summary>
    public virtual async Task<Dictionary<Guid, IReadOnlyList<(DateOnly Date, DayKind Kind)>>> ResolveKindsOutsideEmploymentAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to)
    {
        var result = new Dictionary<Guid, IReadOnlyList<(DateOnly Date, DayKind Kind)>>();
        var dates = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToList();
        var partial = (await _employees.GetListByIdsAsync(employeeIds, includeDetails: true))
            .Where(e => dates.Any(e.IsActiveOn) && !dates.All(e.IsActiveOn)).ToList();
        if (partial.Count == 0) return result;

        var ctx = await LoadContextAsync(from, to);
        var assignments = (await _assignments.GetListByEmployeesInRangeAsync(partial.Select(e => e.Id).ToList(), from, to)).ToLookup(a => a.EmployeeId);
        foreach (var employee in partial)
        {
            var own = assignments[employee.Id].ToList();
            var active = dates.Where(employee.IsActiveOn).ToList();
            var kinds = new List<(DateOnly Date, DayKind Kind)>();
            foreach (var date in dates.Where(d => !employee.IsActiveOn(d)))
            {
                var reference = active.Where(d => d < date).DefaultIfEmpty(active[0]).Max();
                if (ScheduleGenerator.ResolveGroup(reference, own, ctx.DefaultGroupId, ctx.Groups) is not { } resolved) continue;
                var group = resolved.Group.AsOf(date);
                var calendar = group.HolidayCalendarCode != null
                    ? ctx.CalendarsForYear(date.Year).GetValueOrDefault(group.HolidayCalendarCode)
                    : ctx.DefaultCalendars.GetValueOrDefault(date.Year);
                kinds.Add((date, ScheduleGenerator.GroupDayKind(group, resolved.Assignment?.AnchorDate, date, ctx.GroupOverrides, calendar)));
            }
            if (kinds.Count > 0) result[employee.Id] = kinds;
        }
        return result;
    }

    /// <summary>这些人在这些日子按考勤组的规律本该是什么日，不看个人的例外排班（调班）。只算给出的日子；解析不出组的日子不返回。</summary>
    public virtual async Task<Dictionary<Guid, IReadOnlyDictionary<DateOnly, DayKind>>> ResolveGroupPatternKindsAsync(IReadOnlyDictionary<Guid, IReadOnlyCollection<DateOnly>> datesByEmployee)
    {
        var result = new Dictionary<Guid, IReadOnlyDictionary<DateOnly, DayKind>>();
        var all = datesByEmployee.Values.SelectMany(d => d).ToList();
        if (all.Count == 0) return result;
        DateOnly from = all.Min(), to = all.Max();
        var ctx = await LoadContextAsync(from, to);
        var assignments = (await _assignments.GetListByEmployeesInRangeAsync(datesByEmployee.Keys.ToList(), from, to)).ToLookup(a => a.EmployeeId);
        foreach (var (employeeId, dates) in datesByEmployee)
        {
            var own = assignments[employeeId].ToList();
            var kinds = new Dictionary<DateOnly, DayKind>();
            foreach (var date in dates)
            {
                if (ScheduleGenerator.ResolveGroup(date, own, ctx.DefaultGroupId, ctx.Groups) is not { } resolved) continue;
                var group = resolved.Group.AsOf(date);
                var calendar = group.HolidayCalendarCode != null
                    ? ctx.CalendarsForYear(date.Year).GetValueOrDefault(group.HolidayCalendarCode)
                    : ctx.DefaultCalendars.GetValueOrDefault(date.Year);
                kinds[date] = ScheduleGenerator.GroupDayKind(group, resolved.Assignment?.AnchorDate, date, ctx.GroupOverrides, calendar);
            }
            if (kinds.Count > 0) result[employeeId] = kinds;
        }
        return result;
    }

    public virtual async Task<ScheduleDecision?> ResolveAsync(Guid employeeId, DateOnly date)
    {
        var previousDate = date.AddDays(-1);
        var ctx = await LoadContextAsync(previousDate, date);
        var employee = await _employees.FindAsync(employeeId);
        if (employee == null || !employee.IsActiveOn(date)) return null;
        var assignments = await _assignments.GetListByEmployeeAsync(employeeId);
        var overrides = await _overrides.GetListInRangeAsync(new[] { employeeId }, previousDate, date);
        await EnsureShiftsLoadedAsync(ctx, overrides);
        var evidence = (await LoadMatchEvidenceAsync(ctx, new[] { employeeId }, new Dictionary<Guid, IReadOnlyList<EmployeeAssignment>> { [employeeId] = assignments }, previousDate, date)).GetValueOrDefault(employeeId);
        ScheduleDecision? Resolve(DateOnly d, ScheduleDecision? previous)
            => ScheduleGenerator.Resolve(new ScheduleInput(employeeId, d, assignments, ctx.DefaultGroupId, overrides, ctx.GroupOverrides, ctx.Groups, ctx.Shifts, ctx.CalendarsForYear(d.Year), ctx.DefaultCalendars.GetValueOrDefault(d.Year), ctx.TimeZone, ctx.ToleranceHours, evidence, previous));
        // 前一天的班次决定哪些凌晨的卡还属于前一天，与生成同一口径
        ScheduleDecision? previousDay = null;
        if (employee.IsActiveOn(previousDate))
        {
            // 前一天解析不出来就当作没有前一天，与 ResolveDays 对邻日的处理一致
            try { previousDay = Resolve(previousDate, null); }
            catch (BusinessException) { }
        }
        return Resolve(date, previousDay);
    }

    /// <summary>逐日解析并截断重叠窗口，返回这名员工在区间内的逐日结果。
    /// 生成与巡检必须走同一段代码：探针拿未截断的窗口比对，会把生成端截断过的行天天报成「已过期」，
    /// 而重排回写的还是同一个值——两边任何一点漂移都会让「报过期 ⇔ 重排会改」失效。
    /// 解析失败的那天记为 Skipped 并交给 <paramref name="onResolveFailed"/> 处理，生成端据此跳过、巡检端据此报错。
    /// 区间两端各多解析一天当裁剪上下文：重排常按天分段（组配置从今天起、分配从生效日起、地平线按缺口），
    /// 区间外的相邻日窗口照样能与首末日重叠，不比就会有两行同时覆盖同一段、同一张打卡被取两次。</summary>
    private List<DayOutcome> ResolveDays(Guid employeeId, DateOnly from, DateOnly to, Context ctx, Employee? employee,
        IReadOnlyList<EmployeeAssignment> assignments, IReadOnlyList<ScheduleOverride> overrides, MatchEvidence? matchEvidence,
        IReadOnlyList<ClosedRange> closed, Action<DateOnly, Exception> onResolveFailed)
    {
        var (start, end) = WithNeighbors(from, to);
        var days = new List<DayOutcome>();
        for (var date = start; date <= end; date = date.AddDays(1))
        {
            var neighbor = date < from || date > to;
            // 已封账周期定格了汇总，重排不得改写其中的排班行；回溯改分配或组是合法操作，只把落在封账内的日子逐日跳过
            if (closed.Covers(date)) { days.Add(new DayOutcome(date, null, true, neighbor)); continue; }
            if (employee == null || !employee.IsActiveOn(date)) { days.Add(new DayOutcome(date, null, false, neighbor)); continue; }
            try
            {
                days.Add(new DayOutcome(date, ScheduleGenerator.Resolve(new ScheduleInput(employeeId, date, assignments, ctx.DefaultGroupId,
                    overrides, ctx.GroupOverrides, ctx.Groups, ctx.Shifts, ctx.CalendarsForYear(date.Year), ctx.DefaultCalendars.GetValueOrDefault(date.Year), ctx.TimeZone, ctx.ToleranceHours, matchEvidence,
                    days.Count > 0 ? days[^1].Decision : null)), false, neighbor));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 邻日解析不出来就当作没有邻日：它不在调用方要的区间里，报它只会让人去查一件本次没打算做的事
                if (!neighbor) onResolveFailed(date, ex);
                days.Add(new DayOutcome(date, null, true, neighbor));
            }
        }
        ClipOverlappingWindows(days, ctx.Shifts, ctx.TimeZone, matchEvidence);
        return days;
    }

    private static (DateOnly From, DateOnly To) WithNeighbors(DateOnly from, DateOnly to) => (from.AddDays(-1), to.AddDays(1));

    /// <summary>只给区间（含邻日）内会落到配了匹配的组的员工加载证据；其余员工不读打卡，排班结果与不匹配时完全一样。</summary>
    private async Task<IReadOnlyDictionary<Guid, MatchEvidence>> LoadMatchEvidenceAsync(Context ctx, IReadOnlyCollection<Guid> employeeIds,
        IReadOnlyDictionary<Guid, IReadOnlyList<EmployeeAssignment>> assignmentsByEmp, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (!ctx.Groups.Values.Any(g => g.Timeline().Any(v => v.Rules.ShiftMatch != null))) return new Dictionary<Guid, MatchEvidence>();
        var (start, end) = WithNeighbors(from, to);
        var needed = employeeIds.Where(id => NeedsMatchEvidence(assignmentsByEmp.GetValueOrDefault(id) ?? Array.Empty<EmployeeAssignment>(), ctx.DefaultGroupId, ctx.Groups, start, end)).ToList();
        return needed.Count == 0 ? new Dictionary<Guid, MatchEvidence>() : await _matchEvidence.LoadAsync(needed, from, to, cancellationToken);
    }

    /// <summary>与生成同一套取组规则（<see cref="ScheduleGenerator.ResolveGroup"/>）逐日判，分配换组与默认组兜底都算在内。</summary>
    private static bool NeedsMatchEvidence(IReadOnlyList<EmployeeAssignment> assignments, Guid? defaultGroupId, IReadOnlyDictionary<Guid, AttendanceGroup> groups, DateOnly from, DateOnly to)
    {
        for (var date = from; date <= to; date = date.AddDays(1))
            if (ScheduleGenerator.ResolveGroup(date, assignments, defaultGroupId, groups) is { } resolved && resolved.Group.AsOf(date).ShiftMatch != null) return true;
        return false;
    }

    private sealed class DayOutcome
    {
        public DateOnly Date { get; }
        public ScheduleDecision? Decision { get; set; }
        public bool Skipped { get; }
        /// <summary>该日窗口被相邻日裁掉过，且被裁的一侧用的是班次自己配的打卡窗口。
        /// 班次上的「不伸进次日」校验只在相邻两天同班次时成立，相邻日换班次仍可能重叠，裁剪必须让人看见。</summary>
        public bool PunchWindowClipped { get; set; }
        /// <summary>区间外的相邻日，只参与裁剪：不新增、不删除，也不计入生成结果与巡检问题。</summary>
        public bool Neighbor { get; }
        public DayOutcome(DateOnly date, ScheduleDecision? decision, bool skipped, bool neighbor)
        { Date = date; Decision = decision; Skipped = skipped; Neighbor = neighbor; }
    }

    /// <summary>
    /// 相邻两日窗口重叠（如夜班次日）时互相截断：无班次日（休息/节假日）的自然日窗口让位给有班次日，
    /// 保证夜班次日凌晨的下班打卡仍归属夜班；两日都有班次时以后一日窗口开始为界截断前一日。
    /// </summary>
    private static bool HasConfiguredWindow(IReadOnlyDictionary<Guid, Shift> shifts, Guid? shiftId, DateOnly date)
        => shiftId is { } id && shifts.TryGetValue(id, out var shift) && shift.AsOf(date).PunchWindowStart.HasValue;

    /// <summary>无班次日，以及按打卡匹配时没有上班卡、班次只是默认占位的日子（挂起、靠单据定、或只凭下班卡按默认班次判的），窗口让位给前一日：
    /// 占位班次不代表当天真会这个时刻来上班，若按它截断，夜班次日早上的下班卡会被这一天抢走。</summary>
    private static bool YieldsToPrevious(ScheduleDecision day)
        => day.ShiftId == null || ScheduleGenerator.IsPlaceholderShift(day);

    private static void ClipOverlappingWindows(List<DayOutcome> days, IReadOnlyDictionary<Guid, Shift> shifts, TimeZoneInfo tz, MatchEvidence? matchEvidence)
    {
        for (var i = 1; i < days.Count; i++)
        {
            var prev = days[i - 1].Decision;
            var cur = days[i].Decision;
            if (prev == null || cur == null || prev.WindowEndUtc <= cur.WindowStartUtc) continue;

            if (prev.ShiftId != null && YieldsToPrevious(cur))
            {
                var start = prev.WindowEndUtc < cur.WindowEndUtc ? prev.WindowEndUtc : cur.WindowEndUtc;
                days[i].Decision = cur with { WindowStartUtc = start };
                days[i].PunchWindowClipped = HasConfiguredWindow(shifts, cur.ShiftId, days[i].Date);
            }
            else
            {
                // 夜班接白班时后一日窗口从凌晨就开始，夜班末段 08:00 的下班卡会被白班抢走：分界不早于夜班末段结束后一分钟，
                // 同一个人不可能夜班下班的同一分钟又打白班上班卡。
                // 但后一日的班次若是靠某张上班卡匹配出来的，那张卡必须留在后一日：前一日靠单据或打卡定成夜班时，
                // 白班 07:57 的上班卡若划给前一日，前一日报班次不符、后一日报缺上班卡，两头都错
                var boundary = cur.WindowStartUtc;
                if (prev.ShiftId is { } prevShiftId && shifts.TryGetValue(prevShiftId, out var prevShiftAnyVersion)
                    && prevShiftAnyVersion.AsOf(days[i - 1].Date) is var prevShift && prevShift.Type != ShiftType.Free)
                {
                    var cap = LocalTime.ToUtc(days[i - 1].Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified) + prevShift.LastSegmentEnd, tz).AddMinutes(1);
                    if (prev.WindowEndUtc < cap) cap = prev.WindowEndUtc;
                    var nextCheckIn = cur.DecidedBy == ScheduleDecidedBy.MatchedByPunch ? cur.MatchedCheckInUtc : null;
                    if (nextCheckIn is { } checkIn && checkIn < cap) cap = checkIn;
                    cap = AfterTrailingCheckOut(cap, prev, nextCheckIn, matchEvidence, tz);
                    if (cap > boundary) boundary = cap;
                }
                days[i - 1].Decision = prev with { WindowEndUtc = boundary };
                days[i - 1].PunchWindowClipped = HasConfiguredWindow(shifts, prev.ShiftId, days[i - 1].Date);
                if (boundary > cur.WindowStartUtc) days[i].Decision = cur with { WindowStartUtc = boundary };
            }
        }
    }

    /// <summary>夜班晚走时，与前一日上班卡配成一对的下班卡留在前一日：分界推到这张卡之后一分钟。
    /// 下班卡配的是它之前最近的上班卡，它配上前一日的卡就说明中间没有后一日的上班卡；仍以前一日窗口末端与后一日定班的上班卡封顶。</summary>
    private static DateTime AfterTrailingCheckOut(DateTime cap, ScheduleDecision prev, DateTime? nextCheckInUtc, MatchEvidence? evidence, TimeZoneInfo tz)
    {
        if (evidence?.CheckOuts is not { Count: > 0 } checkOuts) return cap;
        DateTime? last = null;
        foreach (var checkOut in checkOuts)
        {
            if (checkOut.PairedInLocal is not { } pairedIn) continue;
            var inUtc = LocalTime.ToUtc(pairedIn, tz);
            var outUtc = LocalTime.ToUtc(checkOut.AtLocal, tz);
            if (inUtc < prev.WindowStartUtc || inUtc >= cap) continue;
            if (outUtc < cap || outUtc >= prev.WindowEndUtc || (nextCheckInUtc is { } next && outUtc >= next)) continue;
            if (last == null || outUtc > last) last = outUtc;
        }
        return last?.AddMinutes(1) ?? cap;
    }

    protected sealed class Context
    {
        public Guid? DefaultGroupId;
        public IReadOnlyDictionary<Guid, AttendanceGroup> Groups = null!;
        public Dictionary<Guid, Shift> Shifts = new();
        public IReadOnlyList<ScheduleOverride> GroupOverrides = null!;
        public Dictionary<int, Dictionary<string, HolidayCalendar>> Calendars = new();
        public Dictionary<int, HolidayCalendar?> DefaultCalendars = new();
        public TimeZoneInfo TimeZone = null!;
        public int ToleranceHours;
        public IReadOnlyDictionary<string, HolidayCalendar> CalendarsForYear(int year) => Calendars.GetValueOrDefault(year) ?? new Dictionary<string, HolidayCalendar>();
    }

    protected virtual async Task<Context> LoadContextAsync(DateOnly from, DateOnly to)
    {
        // 连停用组一起载入：停用只表示不能再往里分配人，历史分配仍要能解析出组，否则重排会把那段历史排班删掉。
        // 与 ScheduleHorizonManager.GetHorizonWindowsAsync 必须同一口径，两边对「谁算数」的判断不一致会让地平线反复补同一段
        var groups = await _groups.GetListAsync(includeDetails: true);
        var groupOverrides = await _overrides.GetListInRangeAsync(groups.Select(g => g.Id).ToList(), from, to);
        var ctx = new Context
        {
            Groups = groups.ToDictionary(g => g.Id),
            GroupOverrides = groupOverrides.Where(o => o.Scope == ScheduleOverrideScope.AttendanceGroup).ToList(),
            ToleranceHours = await _settingProvider.GetAsync<int>(AttendanceSettings.ScheduleWindowToleranceHours),
        };
        await EnsureShiftsLoadedAsync(ctx, groups.SelectMany(g => g.ReferencedShiftIds));
        await EnsureShiftsLoadedAsync(ctx, ctx.GroupOverrides);
        ctx.DefaultGroupId = await _horizon.GetDefaultGroupIdAsync();
        ctx.TimeZone = await _tenantTimeZone.GetAsync();
        // 各版本引用的日历都要载入：补排生效日之前的日子用的是旧版本的日历
        var codes = groups.SelectMany(g => g.ReferencedCalendarCodes).Distinct().ToList();
        for (var year = from.Year; year <= to.Year; year++)
        {
            ctx.Calendars[year] = (await _calendars.GetActiveListByCodesAsync(codes, year)).ToDictionary(c => c.Code);
            ctx.DefaultCalendars[year] = await _calendars.FindDefaultAsync(year);
        }
        return ctx;
    }

    /// <summary>生成所覆盖的年份里，默认日历缺失或一条条目都没有的那些年。留空的日历会把春节国庆排成普通工作日，
    /// 而库里看不出区别——不拦生成（限制类默认关闭），但要让调用方有话可说。
    /// 只看 from..to 的年份，不看邻日上下文：为了算 12/31 而多加载的次年不是在给次年排班。</summary>
    private static List<int> EmptyDefaultCalendarYears(Context ctx, DateOnly from, DateOnly to)
    {
        var years = new List<int>();
        for (var year = from.Year; year <= to.Year; year++)
        {
            var calendar = ctx.DefaultCalendars.GetValueOrDefault(year);
            if (calendar == null || calendar.Entries.Count == 0) years.Add(year);
        }
        return years;
    }

    private Task EnsureShiftsLoadedAsync(Context ctx, IEnumerable<ScheduleOverride> overrides)
        => EnsureShiftsLoadedAsync(ctx, overrides.Where(o => o.ShiftId.HasValue).Select(o => o.ShiftId!.Value));

    private async Task EnsureShiftsLoadedAsync(Context ctx, IEnumerable<Guid> shiftIds)
    {
        var missing = shiftIds.Where(id => !ctx.Shifts.ContainsKey(id)).Distinct().ToList();
        if (missing.Count == 0) return;
        foreach (var shift in await _shifts.GetListByIdsAsync(missing))
            ctx.Shifts[shift.Id] = shift;
    }
}
