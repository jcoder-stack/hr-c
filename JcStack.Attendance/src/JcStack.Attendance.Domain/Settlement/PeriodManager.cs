using JcStack.Attendance.Import;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Volo.Abp;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Settlement;

public class PeriodManager : DomainService
{
    private readonly IAttendancePeriodRepository _periods;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IAttendanceDayRepository _days;
    private readonly IRecalculationRunRepository _runs;
    private readonly ISettingProvider _settings;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IScheduleRegenerationQueue _regenerations;
    private readonly IAttendanceGroupRepository _groups;
    private readonly ISettlementLock _settlementLock;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly EmployeeGroupNameResolver _groupNames;
    private readonly IPeriodCreationLock _creationLock;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ScheduleManager _scheduleManager;
    private readonly IImportBatchRepository _importBatches;

    public PeriodManager(IAttendancePeriodRepository periods, IEmployeeDayScheduleRepository schedules, IEmployeePeriodSummaryRepository summaries, IAttendanceDayRepository days,
        IRecalculationRunRepository runs, ISettingProvider settings, ITenantTimeZoneProvider tenantTimeZone, IScheduleRegenerationQueue regenerations, IAttendanceGroupRepository groups, ISettlementLock settlementLock,
        IEmployeeRepository employees, IDepartmentRepository departments, EmployeeGroupNameResolver groupNames, IPeriodCreationLock creationLock, IUnitOfWorkManager unitOfWorkManager, ScheduleManager scheduleManager, IImportBatchRepository importBatches)
    {
        _importBatches = importBatches;
        _periods = periods; _schedules = schedules; _summaries = summaries; _days = days; _runs = runs; _settings = settings; _tenantTimeZone = tenantTimeZone; _regenerations = regenerations; _groups = groups; _settlementLock = settlementLock;
        _employees = employees; _departments = departments; _groupNames = groupNames; _creationLock = creationLock; _unitOfWorkManager = unitOfWorkManager; _scheduleManager = scheduleManager;
    }

    /// <summary>从最早排班日所在周期补到当前周期的下一个周期；已存在的周期不动，起始日改动只影响之后新派生的周期。</summary>
    public virtual async Task<List<AttendancePeriod>> EnsurePeriodsAsync()
    {
        var startDay = await _settings.GetAsync<int>(AttendanceSettings.PeriodStartDay);
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var first = PeriodCalendar.Derive((await _schedules.GetMinDateAsync()) ?? today, startDay);
        var last = PeriodCalendar.Next(PeriodCalendar.Derive(today, startDay), startDay);
        var existing = await _periods.GetListAsync(null, null);
        if (DeriveMissing(existing, first, last, startDay).Count == 0) return existing;

        // 这个方法也被 GET 调用，外层工作单元没有事务、事务级锁留不住，必须自开事务；提交后等锁的请求才能读到新周期
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
        {
            await _creationLock.AcquireAsync();
            foreach (var period in DeriveMissing(await _periods.GetListAsync(null, null), first, last, startDay))
                await _periods.InsertAsync(period);
            await uow.CompleteAsync();
        }
        return await _periods.GetListAsync(null, null);
    }

    private List<AttendancePeriod> DeriveMissing(IReadOnlyCollection<AttendancePeriod> existing, PeriodRange first, PeriodRange last, int startDay)
    {
        var known = existing.ToList();
        var missing = new List<AttendancePeriod>();
        for (var p = first; p.From <= last.From; p = PeriodCalendar.Next(p, startDay))
        {
            if (known.Any(e => e.Code == p.Code)) continue;
            // 起始日改动后新派生的周期可能早于最近一个已存在周期的结束日；裁掉重叠部分而不是产生交叉周期
            var latestExisting = known.Where(e => e.DateFrom < p.From).OrderByDescending(e => e.DateTo).FirstOrDefault();
            var from = p.From;
            if (latestExisting != null && latestExisting.DateTo.AddDays(1) > from) from = latestExisting.DateTo.AddDays(1);
            if (from > p.To) continue;
            var period = new AttendancePeriod(GuidGenerator.Create(), CurrentTenant.Id, p.Code, from, p.To);
            missing.Add(period);
            known.Add(period);
        }
        return missing;
    }

    public virtual async Task<AttendancePeriod> GetRequiredAsync(string code)
    {
        PeriodCalendar.Parse(code);
        return await _periods.FindByCodeAsync(code) ?? throw new BusinessException(AttendanceErrorCodes.PeriodNotFound).WithData("Code", code);
    }

    public virtual async Task<int> StandardWorkdayMinutesForAsync(AttendancePeriod period)
        => period.IsClosed && period.StandardWorkdayMinutesSnapshot.HasValue ? period.StandardWorkdayMinutesSnapshot.Value : await _settings.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes);

    /// <summary>当前租户设置的「照算出勤」口径，四种计薪方式各一套假别；落库汇总与单人现算共用。</summary>
    public virtual async Task<AttendanceCreditRules> GetAttendanceCreditRulesAsync()
        => new(await _settings.GetAsync<bool>(AttendanceSettings.CalcPublicHolidayCountsAsAttendance),
            AttendanceCreditRule.ParseLeaveTypes(await _settings.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendance)),
            AttendanceCreditRule.ParseLeaveTypes(await _settings.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourly)),
            AttendanceCreditRule.ParseLeaveTypes(await _settings.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceHourly)),
            AttendanceCreditRule.ParseLeaveTypes(await _settings.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendancePiece)),
            AttendanceCreditRule.ParseLeaveTypes(await _settings.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourlyWeekday)));

    /// <summary>这批人当前的计薪方式与用工主体，落进汇总行并决定各人用哪套算出勤假别。</summary>
    public virtual async Task<Dictionary<Guid, (PayType? PayType, string? LaborEntity)>> ResolvePayProfilesAsync(IReadOnlyCollection<Guid> employeeIds)
        => (await _employees.GetListByIdsAsync(employeeIds)).ToDictionary(e => e.Id, e => (e.PayType, e.LaborEntity));

    /// <summary>开了「入离职当月应出勤按整月」时，这批人在周期内不在职的日子各是什么日；没开时为空。落库汇总与单人现算共用。</summary>
    public virtual async Task<Dictionary<Guid, IReadOnlyList<(DateOnly Date, DayKind Kind)>>> GetNotEmployedDayKindsAsync(AttendancePeriod period, IReadOnlyCollection<Guid> employeeIds)
        => await _settings.GetAsync<bool>(AttendanceSettings.CalcScheduledDaysCoverWholePeriod)
            ? await _scheduleManager.ResolveKindsOutsideEmploymentAsync(employeeIds, period.DateFrom, period.DateTo)
            : new Dictionary<Guid, IReadOnlyList<(DateOnly Date, DayKind Kind)>>();

    /// <summary>开了「应出勤按考勤组标准规律」时，这些排班里个人调过班的日子按本组规律本该是什么日；没开或没有调班时为空。落库汇总与单人现算共用。</summary>
    public virtual async Task<Dictionary<Guid, IReadOnlyDictionary<DateOnly, DayKind>>> GetGroupPatternKindsAsync(IEnumerable<EmployeeDaySchedule> schedules)
    {
        var adjusted = schedules.Where(s => s.DecidedBy == ScheduleDecidedBy.EmployeeOverride).GroupBy(s => s.EmployeeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<DateOnly>)g.Select(s => s.Date).ToList());
        return adjusted.Count > 0 && await _settings.GetAsync<bool>(AttendanceSettings.CalcScheduledDaysFollowGroupPattern)
            ? await _scheduleManager.ResolveGroupPatternKindsAsync(adjusted)
            : new Dictionary<Guid, IReadOnlyDictionary<DateOnly, DayKind>>();
    }

    public static IReadOnlyDictionary<DateOnly, DayKind> GroupPatternOf(Dictionary<Guid, IReadOnlyDictionary<DateOnly, DayKind>> kinds, Guid employeeId)
        => kinds.GetValueOrDefault(employeeId) ?? new Dictionary<DateOnly, DayKind>();

    public virtual async Task<SummarizeOutcome> SummarizeAsync(AttendancePeriod period)
    {
        if (period.IsClosed) throw new BusinessException(AttendanceErrorCodes.PeriodClosed).WithData("Code", period.Code);
        return await SummarizeCoreAsync(period, await _settings.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes), await GetAttendanceCreditRulesAsync());
    }

    /// <summary>只重算一个人的周期汇总：人工纠正是逐人操作，等整期汇总跑完不现实。封账周期已定格，跳过。</summary>
    public virtual async Task SummarizeEmployeeAsync(AttendancePeriod period, Guid employeeId)
    {
        if (period.IsClosed) return;
        var schedules = await _schedules.GetListAsync(employeeId, period.DateFrom, period.DateTo);
        var row = await _summaries.FindAsync(period.Id, employeeId);
        if (schedules.Count == 0)
        {
            // 整段排班没了（登记了离职日期、分配缩短）时汇总行要跟着删，整期汇总就是这么收尾的；
            // 这里若只是返回，月报上那个月的旷工天会一直挂着，登记离职日期看不出任何变化
            if (row != null) await _summaries.DeleteAsync(row);
            return;
        }

        var isNew = row == null;
        row ??= new EmployeePeriodSummary(GuidGenerator.Create(), CurrentTenant.Id, period.Id, employeeId);
        var owner = (await ResolveOwnersAsync(period, new[] { employeeId }))[employeeId];
        var pay = (await ResolvePayProfilesAsync(new[] { employeeId })).GetValueOrDefault(employeeId);
        var mode = (await ResolveSettlementModesAsync(schedules)).GetValueOrDefault(employeeId);
        bool changed;
        if (mode == SettlementMode.Manual)
        {
            changed = row.Apply(SummaryResult.Empty) | row.SetSettlementMode(SettlementMode.Manual);
        }
        else
        {
            var standard = await _settings.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes);
            var days = await _days.GetListAsync(employeeId, period.DateFrom, period.DateTo);
            var overtime = await OvertimeReview.GetEffectiveMinutesAsync(new[] { employeeId }, period.DateFrom, period.DateTo, days);
            changed = row.Apply(PeriodSummarizer.Summarize(new SummaryInput(schedules, days, standard, (await GetAttendanceCreditRulesAsync()).For(pay.PayType), NotEmployedOf(await GetNotEmployedDayKindsAsync(period, new[] { employeeId }), employeeId),
                GroupPatternOf(await GetGroupPatternKindsAsync(schedules), employeeId), ReviewedOvertimeOf(overtime, employeeId)))) | row.SetSettlementMode(mode);
        }
        changed |= row.SetOwner(owner.DepartmentName, owner.AttendanceGroupName) | row.SetPayProfile(pay.PayType, pay.LaborEntity);
        if (isNew) await _summaries.InsertAsync(row);
        else if (changed) await _summaries.UpdateAsync(row);
    }

    /// <summary>每人该周期一行的核算方式。任一天落在人工核算组 → 人工（一行工资不能一半机器一半人工，月中换组也整月人工）；
    /// 排班日全部落在全勤推定组 → 全勤推定；其余为系统，数字按每天自己的方式合计。落库汇总与单人现算共用这一判定。</summary>
    public virtual async Task<Dictionary<Guid, SettlementMode>> ResolveSettlementModesAsync(IEnumerable<EmployeeDaySchedule> schedules)
    {
        var list = schedules.ToList();
        var groupIds = list.Where(s => s.AttendanceGroupId.HasValue).Select(s => s.AttendanceGroupId!.Value).Distinct().ToList();
        var groups = groupIds.Count == 0 ? new Dictionary<Guid, AttendanceGroup>()
            : (await _groups.GetListByIdsAsync(groupIds)).ToDictionary(g => g.Id);
        SettlementMode ModeOf(EmployeeDaySchedule s) => s.AttendanceGroupId is { } id && groups.TryGetValue(id, out var g) ? g.AsOf(s.Date).SettlementMode : SettlementMode.System;
        return list.GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g =>
            g.Any(s => ModeOf(s) == SettlementMode.Manual) ? SettlementMode.Manual
            : g.All(s => ModeOf(s) == SettlementMode.PresumedPresent) ? SettlementMode.PresumedPresent
            : SettlementMode.System);
    }

    /// <summary>这批人在该周期的部门与考勤组，落进汇总行也供单人现算复用。周期内换过组的取覆盖天数最多的那个组。</summary>
    public virtual async Task<Dictionary<Guid, (string? DepartmentName, string? AttendanceGroupName)>> ResolveOwnersAsync(AttendancePeriod period, IReadOnlyCollection<Guid> employeeIds)
    {
        var employees = (await _employees.GetListByIdsAsync(employeeIds)).ToDictionary(e => e.Id);
        // 部门名以 Department 主数据为准，而非 Employee 上可能过期的快照
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var groupNames = await _groupNames.ResolveAsync(employeeIds, period.DateFrom, period.DateTo);

        return employeeIds.Distinct().ToDictionary(id => id, id =>
        {
            var employee = employees.GetValueOrDefault(id);
            return (employee != null ? DepartmentPathText.Join(employee, departments) : null, groupNames.GetValueOrDefault(id));
        });
    }

    private OvertimeReviewLoader OvertimeReview => LazyServiceProvider.LazyGetRequiredService<OvertimeReviewLoader>();

    /// <summary>这个人逐日计入的加班；没有任何加班的人是空表，不是系统数。</summary>
    public static IReadOnlyDictionary<DateOnly, int> ReviewedOvertimeOf(Dictionary<Guid, IReadOnlyDictionary<DateOnly, int>> overtime, Guid employeeId)
        => overtime.GetValueOrDefault(employeeId) ?? new Dictionary<DateOnly, int>();

    public static IReadOnlyList<(DateOnly Date, DayKind Kind)> NotEmployedOf(Dictionary<Guid, IReadOnlyList<(DateOnly Date, DayKind Kind)>> kinds, Guid employeeId)
        => kinds.GetValueOrDefault(employeeId) ?? Array.Empty<(DateOnly Date, DayKind Kind)>();

    /// <summary>
    /// 周期还没过完时截至 <paramref name="asOf"/> 的汇总：与落库汇总同一套算法，只是排班、日结果、不在职日、加班核对都只取到这一天，
    /// 应出勤与实出勤因此对得上。只读，不落库；人工核算的人由调用方排除。<paramref name="asOf"/> 早于周期开始时每人都是空结果。
    /// </summary>
    public virtual async Task<Dictionary<Guid, SummaryResult>> SummarizeAsOfAsync(AttendancePeriod period, DateOnly asOf, IReadOnlyDictionary<Guid, PayType?> payTypes)
    {
        var to = asOf < period.DateTo ? asOf : period.DateTo;
        if (to < period.DateFrom) return payTypes.Keys.ToDictionary(id => id, _ => SummaryResult.Empty);
        var employeeIds = payTypes.Keys.ToList();
        var standard = await _settings.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes);
        var credit = await GetAttendanceCreditRulesAsync();
        var scheduleList = await _schedules.GetListByEmployeesAsync(employeeIds, period.DateFrom, to);
        var schedules = scheduleList.GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeDaySchedule>)g.ToList());
        var days = (await _days.GetListByEmployeesAsync(employeeIds, period.DateFrom, to)).GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<AttendanceDay>)g.ToList());
        var notEmployed = (await GetNotEmployedDayKindsAsync(period, employeeIds))
            .ToDictionary(x => x.Key, x => (IReadOnlyList<(DateOnly Date, DayKind Kind)>)x.Value.Where(k => k.Date <= to).ToList());
        var groupPattern = await GetGroupPatternKindsAsync(scheduleList);
        var overtime = await OvertimeReview.GetEffectiveMinutesAsync(employeeIds, period.DateFrom, to, days.Values.SelectMany(d => d));
        return employeeIds.ToDictionary(id => id, id => PeriodSummarizer.Summarize(new SummaryInput(
            schedules.GetValueOrDefault(id) ?? Array.Empty<EmployeeDaySchedule>(), days.GetValueOrDefault(id) ?? Array.Empty<AttendanceDay>(), standard,
            credit.For(payTypes[id]), NotEmployedOf(notEmployed, id), GroupPatternOf(groupPattern, id), ReviewedOvertimeOf(overtime, id))));
    }

    /// <summary>租户时区的今天：周期过没过完以它为准。</summary>
    public virtual async Task<DateOnly> GetTodayAsync() => LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());

    private async Task<SummarizeOutcome> SummarizeCoreAsync(AttendancePeriod period, int standard, AttendanceCreditRules credit)
    {
        var employeeIds = await _schedules.GetEmployeeIdsWithScheduleAsync(period.DateFrom, period.DateTo);
        var schedules = (await _schedules.GetListByEmployeesAsync(employeeIds, period.DateFrom, period.DateTo)).GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeDaySchedule>)g.ToList());
        var days = (await _days.GetListByEmployeesAsync(employeeIds, period.DateFrom, period.DateTo)).GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<AttendanceDay>)g.ToList());
        var existing = (await _summaries.GetListByPeriodAsync(period.Id)).ToDictionary(s => s.EmployeeId);
        var modes = await ResolveSettlementModesAsync(schedules.Values.SelectMany(s => s));
        var owners = await ResolveOwnersAsync(period, employeeIds);
        var payProfiles = await ResolvePayProfilesAsync(employeeIds);
        var notEmployed = await GetNotEmployedDayKindsAsync(period, employeeIds);
        var groupPattern = await GetGroupPatternKindsAsync(schedules.Values.SelectMany(s => s));
        var overtime = await OvertimeReview.GetEffectiveMinutesAsync(employeeIds, period.DateFrom, period.DateTo, days.Values.SelectMany(d => d));
        int changedRows = 0, uncalculated = 0;
        foreach (var employeeId in employeeIds)
        {
            var row = existing.GetValueOrDefault(employeeId);
            var isNew = row == null;
            row ??= new EmployeePeriodSummary(GuidGenerator.Create(), CurrentTenant.Id, period.Id, employeeId);
            var mode = modes.GetValueOrDefault(employeeId);
            var pay = payProfiles.GetValueOrDefault(employeeId);
            bool changed;
            if (mode == SettlementMode.Manual)
            {
                changed = row.Apply(SummaryResult.Empty) | row.SetSettlementMode(SettlementMode.Manual);
            }
            else
            {
                var result = PeriodSummarizer.Summarize(new SummaryInput(schedules.GetValueOrDefault(employeeId) ?? Array.Empty<EmployeeDaySchedule>(), days.GetValueOrDefault(employeeId) ?? Array.Empty<AttendanceDay>(), standard, credit.For(pay.PayType), NotEmployedOf(notEmployed, employeeId), GroupPatternOf(groupPattern, employeeId), ReviewedOvertimeOf(overtime, employeeId)));
                uncalculated += result.Figures.ScheduledDays - result.Figures.CalculatedDays;
                changed = row.Apply(result) | row.SetSettlementMode(mode);
            }
            var owner = owners[employeeId];
            changed |= row.SetOwner(owner.DepartmentName, owner.AttendanceGroupName) | row.SetPayProfile(pay.PayType, pay.LaborEntity);
            if (isNew) { await _summaries.InsertAsync(row); changedRows++; }
            else if (changed) { await _summaries.UpdateAsync(row); changedRows++; }
        }
        await _summaries.DeleteByPeriodExceptAsync(period.Id, employeeIds);
        period.MarkSummarized(Clock.Now, employeeIds.Count);
        await _periods.UpdateAsync(period);
        return new SummarizeOutcome(employeeIds.Count, changedRows, uncalculated);
    }

    /// <summary>
    /// 列出封账当下所有被挡住的原因（不短路，按枚举顺序）：已封账、周期未结束、有进行中的重算、有排队中的重排、缺花名册。
    /// 结算锁被占用是瞬时状态，不算阻断项，只在真封账时报。
    /// </summary>
    public virtual async Task<IReadOnlyList<PeriodCloseBlockerInfo>> GetCloseBlockersAsync(AttendancePeriod period)
    {
        var blockers = new List<PeriodCloseBlockerInfo>();
        if (period.IsClosed) blockers.Add(new PeriodCloseBlockerInfo(PeriodCloseBlocker.AlreadyClosed, null));
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        if (period.DateTo >= today) blockers.Add(new PeriodCloseBlockerInfo(PeriodCloseBlocker.NotEnded, null));
        var active = await _runs.GetActiveOverlappingAsync(period.DateFrom, period.DateTo);
        if (active.Count > 0) blockers.Add(new PeriodCloseBlockerInfo(PeriodCloseBlocker.RecalculationRunning, active[0].Id));
        // 排队中的重排跑起来会被封账逐日跳过，那个月会一直停在改配置之前的排班上
        if (await _regenerations.HasPendingOverlappingAsync(period.DateFrom, period.DateTo))
            blockers.Add(new PeriodCloseBlockerInfo(PeriodCloseBlocker.RegenerationPending, null));
        // 同步不等花名册，所以月报定格之前要补上：没有它，当月入职的人不在表里，离职的人还按在职算
        if (!period.IsClosed && (await GetRosterMissingMonthsAsync(period)).Count > 0)
            blockers.Add(new PeriodCloseBlockerInfo(PeriodCloseBlocker.RosterMissing, null));
        return blockers;
    }

    /// <summary>周期里已经开始、还没导入花名册的月份（月首日）；见 <see cref="RosterPresence.MissingMonths"/>。</summary>
    public virtual async Task<IReadOnlyList<DateOnly>> GetRosterMissingMonthsAsync(AttendancePeriod period)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        return RosterPresence.MissingMonths(period.DateFrom, period.DateTo, today, await _importBatches.FindEarliestHrRosterMonthAsync(),
            await _importBatches.GetHrRosterMonthsAsync(RosterPresence.MonthOf(period.DateFrom), period.DateTo));
    }

    /// <summary>封账 = 最后一次汇总并定格：周期必须已结束、没有进行中的重算、没有排队中的重排。</summary>
    public virtual async Task<SummarizeOutcome> CloseAsync(AttendancePeriod period, Guid? userId)
    {
        // 与发起重算互斥：避免这里读到「无活跃 Run」的同时另一个请求插入 Run 并把作业排上队，导致重算跑到一半被封账逐日跳过
        if (!await _settlementLock.TryAcquireAsync())
            throw new BusinessException(AttendanceErrorCodes.SettlementBusy);
        var first = (await GetCloseBlockersAsync(period)).FirstOrDefault();
        if (first != null)
        {
            var error = new BusinessException(first.Kind switch
            {
                PeriodCloseBlocker.AlreadyClosed => AttendanceErrorCodes.PeriodAlreadyClosed,
                PeriodCloseBlocker.NotEnded => AttendanceErrorCodes.PeriodNotEnded,
                PeriodCloseBlocker.RecalculationRunning => AttendanceErrorCodes.PeriodRecalculationRunning,
                PeriodCloseBlocker.RosterMissing => AttendanceErrorCodes.PeriodRosterMissing,
                _ => AttendanceErrorCodes.PeriodRegenerationPending
            }).WithData("Code", period.Code);
            if (first.Kind == PeriodCloseBlocker.RosterMissing)
                error.WithData("Months", string.Join("、", (await GetRosterMissingMonthsAsync(period)).Select(m => m.ToString("yyyy-MM"))));
            if (first.RunId.HasValue) error.WithData("RunId", first.RunId.Value);
            throw error;
        }
        var standard = await _settings.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes);
        var outcome = await SummarizeCoreAsync(period, standard, await GetAttendanceCreditRulesAsync());
        period.Close(userId, Clock.Now, standard);
        await _periods.UpdateAsync(period);
        return outcome;
    }

    public virtual async Task ReopenAsync(AttendancePeriod period, Guid? userId, string reason)
    {
        period.Reopen(userId, reason, Clock.Now);
        await _periods.UpdateAsync(period);
    }
}
