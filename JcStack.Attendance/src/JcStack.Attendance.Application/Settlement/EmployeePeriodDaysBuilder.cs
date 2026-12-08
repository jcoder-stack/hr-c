using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Users;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Settlement;

public sealed record EmployeePeriodDetail(List<EmployeePeriodDayDto> Days, List<PeriodDayRequestDto> Requests, List<PeriodMakeupRequestDto> Makeups);

/// <summary>周期日历：按排班行逐日拼出计算结果或未计算原因，供单人视图与导出展示。</summary>
public class EmployeePeriodDaysBuilder : ITransientDependency
{
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceDayRepository _days;
    private readonly IShiftRepository _shifts;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IClosedPeriodGuard _closed;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClock _clock;
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionEffectResolver _effects;
    private readonly CorrectionPresenter _presenter;
    private readonly IImportBatchRepository _batches;
    private readonly IEmployeeRuleSpanRepository _ruleSpans;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IEmployeeRepository _employees;
    private readonly RuleNameMatcher _ruleMatcher;
    private readonly HalfDayTimeResolver _halfDayTimes;
    private readonly PeriodManager _periodManager;
    private readonly IRequestPolicyRepository _requestPolicies;
    private readonly IMakeupRequestRepository _makeups;
    private readonly MakeupCutoffCalendar _cutoffs;
    private readonly IUserDisplayNameResolver _userNames;

    public EmployeePeriodDaysBuilder(IEmployeeDayScheduleRepository schedules, IAttendanceDayRepository days, IShiftRepository shifts, IAttendanceGroupRepository groups, IClosedPeriodGuard closed,
        ITenantTimeZoneProvider tenantTimeZone, IClock clock, IPunchRecordRepository punches, ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips,
        ICorrectionRepository corrections, CorrectionEffectResolver effects, CorrectionPresenter presenter, IImportBatchRepository batches,
        IEmployeeRuleSpanRepository ruleSpans, IEmployeeAssignmentRepository assignments, IEmployeeRepository employees, RuleNameMatcher ruleMatcher,
        HalfDayTimeResolver halfDayTimes, PeriodManager periodManager, IRequestPolicyRepository requestPolicies, IMakeupRequestRepository makeups, MakeupCutoffCalendar cutoffs, IUserDisplayNameResolver userNames)
    {
        _schedules = schedules; _days = days; _shifts = shifts; _groups = groups; _closed = closed; _tenantTimeZone = tenantTimeZone; _clock = clock;
        _punches = punches; _leaves = leaves; _outings = outings; _trips = trips; _corrections = corrections; _effects = effects; _presenter = presenter; _batches = batches;
        _ruleSpans = ruleSpans; _assignments = assignments; _employees = employees; _ruleMatcher = ruleMatcher; _halfDayTimes = halfDayTimes; _periodManager = periodManager; _requestPolicies = requestPolicies; _makeups = makeups; _cutoffs = cutoffs; _userNames = userNames;
    }

    /// <summary>复核视图一个人的整月：逐日明细、全部申请与补卡单出自同一批读取。申请不论那天有没有排班、任何状态都列；
    /// 补卡单按补卡日期落在周期内的取。排班与日结果由调用方传入，它算汇总时已经读过。</summary>
    public virtual async Task<EmployeePeriodDetail> BuildDetailAsync(Guid employeeId, AttendancePeriod period, RecalculationRun? lastRun, List<EmployeeDaySchedule> schedules, List<AttendanceDay> days)
    {
        var (built, context, tz) = await BuildCoreAsync(new List<Guid> { employeeId }, period, lastRun, includeContext: true, includePunches: false,
            schedules.GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.ToList()),
            days.GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g => g.ToDictionary(d => d.Date)));
        var makeups = context!.Makeups
            .Where(m => m.Date >= period.DateFrom && m.Date <= period.DateTo)
            .OrderBy(m => m.Date).ThenBy(m => m.PunchTimeUtc)
            .Select(m => new PeriodMakeupRequestDto
            {
                Id = m.Id, Date = m.Date, PunchType = m.PunchType, SlotText = m.SlotText, PunchTimeLocal = LocalTime.ToLocal(m.PunchTimeUtc, tz),
                Status = m.Status, Reason = m.Reason, ApprovalComment = m.ApprovalComment, ExternalRecordId = m.ExternalRecordId, Manual = m.CorrectionId.HasValue,
                CreatorId = m.CorrectionId.HasValue ? m.CreatorId : null, CreatedLocal = m.CorrectionId.HasValue ? LocalTime.ToLocal(m.CreationTime, tz) : null
            }).ToList();
        var makeupCreators = await _userNames.ResolveAsync(makeups.Where(m => m.CreatorId.HasValue).Select(m => m.CreatorId!.Value));
        foreach (var m in makeups.Where(m => m.CreatorId.HasValue)) m.CreatorName = makeupCreators.GetValueOrDefault(m.CreatorId!.Value);
        return new EmployeePeriodDetail(built.GetValueOrDefault(employeeId) ?? new List<EmployeePeriodDayDto>(), context.Requests.GetValueOrDefault(employeeId) ?? new List<PeriodDayRequestDto>(), makeups);
    }

    /// <summary>一次取全部人的排班、日结果、班次与封账区间再逐人组装：整月导出按人各查一遍会把查询数量放大到员工数的几倍。
    /// <paramref name="includeContext"/> 另外拉打卡、全部状态的申请与纠正记录，只有复核视图要；<paramref name="includePunches"/> 只拉打卡，
    /// 供逐日导出列最早 / 最晚打卡，不为用不上的申请与纠正明细多扫表。</summary>
    public virtual async Task<Dictionary<Guid, List<EmployeePeriodDayDto>>> BuildManyAsync(IReadOnlyCollection<Guid> employeeIds, AttendancePeriod period, RecalculationRun? lastRun, bool includeContext = false, bool includePunches = false)
    {
        var ids = employeeIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, List<EmployeePeriodDayDto>>();
        var schedulesByEmployee = (await _schedules.GetListByEmployeesAsync(ids, period.DateFrom, period.DateTo)).GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        var daysByEmployee = (await _days.GetListByEmployeesAsync(ids, period.DateFrom, period.DateTo)).GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g => g.ToDictionary(d => d.Date));
        return (await BuildCoreAsync(ids, period, lastRun, includeContext, includePunches, schedulesByEmployee, daysByEmployee)).Days;
    }

    private async Task<(Dictionary<Guid, List<EmployeePeriodDayDto>> Days, DayContext? Context, TimeZoneInfo Tz)> BuildCoreAsync(List<Guid> ids, AttendancePeriod period, RecalculationRun? lastRun, bool includeContext, bool includePunches,
        Dictionary<Guid, List<EmployeeDaySchedule>> schedulesByEmployee, Dictionary<Guid, Dictionary<DateOnly, AttendanceDay>> daysByEmployee)
    {
        var result = new Dictionary<Guid, List<EmployeePeriodDayDto>>();
        var tz = await _tenantTimeZone.GetAsync(); var now = _clock.Now;
        var allSchedules = schedulesByEmployee.Values.SelectMany(s => s).ToList();
        var shifts = (await _shifts.GetListByIdsAsync(allSchedules.Where(s => s.ShiftId.HasValue).Select(s => s.ShiftId!.Value).Distinct().ToList())).ToDictionary(s => s.Id);
        // 判罚阶梯来自考勤组：折算与否要按它现算，光看段上的结果数字分不出折算发生过
        var groups = (await _groups.GetListByIdsAsync(allSchedules.Where(s => s.AttendanceGroupId.HasValue).Select(s => s.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(g => g.Id);
        var closed = await _closed.GetClosedRangesAsync(period.DateFrom, period.DateTo);
        var wholeEnd = await _batches.GetPunchDataEndAsync();
        var ownEnds = await _batches.GetEmployeePunchDataEndsAsync(ids);
        var failedDates = lastRun?.FailedItems.GroupBy(f => f.EmployeeId).ToDictionary(g => g.Key, g => g.Select(f => f.Date).ToHashSet()) ?? new Dictionary<Guid, HashSet<DateOnly>>();
        DateTime Local(DateTime utc) => LocalTime.ToLocal(utc, tz);
        // 与月报同一个基数（已封账的周期用封账时的快照）
        var standardWorkdayMinutes = await _periodManager.StandardWorkdayMinutesForAsync(period);
        var requestPolicies = new RequestDurationPolicies(await _requestPolicies.GetListAsync());
        var context = includeContext || includePunches ? await LoadContextAsync(ids, period, schedulesByEmployee, includeContext, tz) : null;
        var fragmentedIntervals = await LoadFragmentedIntervalsAsync(ids, period, daysByEmployee, context);

        foreach (var employeeId in ids)
        {
            var punchDataEnd = PunchDataEnd.Effective(wholeEnd, ownEnds.TryGetValue(employeeId, out var ownEnd) ? ownEnd : null);
            var schedules = schedulesByEmployee.GetValueOrDefault(employeeId) ?? new List<EmployeeDaySchedule>();
            var days = daysByEmployee.GetValueOrDefault(employeeId) ?? new Dictionary<DateOnly, AttendanceDay>();
            var failed = failedDates.GetValueOrDefault(employeeId) ?? new HashSet<DateOnly>();
            var punches = context?.Punches.GetValueOrDefault(employeeId) ?? new List<PunchRecord>();
            var requests = context?.Requests.GetValueOrDefault(employeeId) ?? new List<PeriodDayRequestDto>();
            var halfDayTimes = context?.HalfDayTimes ?? new Dictionary<Guid, HalfDayTimes>();
            var hourly = context?.HourlyIntervals ?? new Dictionary<Guid, UtcInterval>();
            var corrections = context?.Corrections.GetValueOrDefault(employeeId) ?? new List<CorrectionDto>();
            var voided = context?.Voided.GetValueOrDefault(employeeId) ?? (IReadOnlySet<Guid>)new HashSet<Guid>();
            var spans = context?.Spans.GetValueOrDefault(employeeId) ?? new List<EmployeeRuleSpan>();
            var rosterAssignments = context?.Assignments.GetValueOrDefault(employeeId) ?? new List<EmployeeAssignment>();
            var employee = context?.Employees.GetValueOrDefault(employeeId);
            var rosterMonths = context?.RosterMonths ?? new List<DateOnly>();
            var mappings = context?.Mappings;
            var allGroups = context?.Groups ?? new Dictionary<Guid, AttendanceGroup>();

            var list = new List<EmployeePeriodDayDto>();
            foreach (var s in schedules.OrderBy(s => s.Date))
            {
                var dto = new EmployeePeriodDayDto { Date = s.Date, Kind = s.Kind, DecidedBy = s.DecidedBy, ShiftName = s.ShiftId.HasValue ? shifts.GetValueOrDefault(s.ShiftId.Value)?.AsOf(s.Date).Name : null };
                if (days.TryGetValue(s.Date, out var d))
                {
                    dto.Calculated = true; dto.CalculatedReason = CalculatedReason.Calculated; dto.CalculatedAtUtc = d.CalculatedAtUtc; dto.SettlementMode = d.SettlementMode;
                    var th = s.ShiftId.HasValue && shifts.TryGetValue(s.ShiftId.Value, out var shift)
                        ? AbsenceThresholds.From(s.AttendanceGroupId.HasValue ? groups.GetValueOrDefault(s.AttendanceGroupId.Value)?.AsOf(s.Date) : null, shift.AsOf(s.Date))
                        : null;
                    dto.Segments = d.Segments.OrderBy(x => x.Index).Select(x => new PeriodDaySegmentDto { Index = x.Index, PlannedStartLocal = Local(x.PlannedStartUtc), PlannedEndLocal = Local(x.PlannedEndUtc), ExpectedStartLocal = Local(x.ExpectedStartUtc), ExpectedEndLocal = Local(x.ExpectedEndUtc), CheckInLocal = x.CheckInUtc.HasValue ? Local(x.CheckInUtc.Value) : null, CheckOutLocal = x.CheckOutUtc.HasValue ? Local(x.CheckOutUtc.Value) : null, ArrivalDelayMinutes = x.ArrivalDelayMinutes, DepartureAdvanceMinutes = x.DepartureAdvanceMinutes, LateMinutes = x.LateMinutes, EarlyLeaveMinutes = x.EarlyLeaveMinutes, AbsentMinutes = x.AbsentMinutes,
                        LateFoldedIntoAbsence = th != null && SegmentEvaluator.FoldsIntoAbsence(x.ArrivalDelayMinutes, th.LateToleranceMinutes, th.LateGrace, th.LateStep),
                        EarlyLeaveFoldedIntoAbsence = th != null && SegmentEvaluator.FoldsIntoAbsence(x.DepartureAdvanceMinutes, th.EarlyLeaveToleranceMinutes, th.EarlyGrace, th.EarlyStep),
                        Flags = x.Flags }).ToList();
                    dto.TotalWorkMinutes = d.Figures.TotalWorkMinutes; dto.OvertimeMinutes = d.Figures.OvertimeMinutes; dto.LateMinutes = d.Figures.LateMinutes; dto.EarlyLeaveMinutes = d.Figures.EarlyLeaveMinutes; dto.AbsentMinutes = d.Figures.AbsentMinutes; dto.LeaveMinutes = d.Figures.LeaveMinutes; dto.OutingMinutes = d.Figures.OutingMinutes; dto.BusinessTripMinutes = d.Figures.BusinessTripMinutes; dto.IssueFlags = d.Figures.IssueFlags; dto.MakeupCount = d.MakeupCount;
                    dto.Warnings = d.Warnings.Select(w => w.Code).ToList(); dto.Requests = d.AppliedRequests.Select(a => $"{a.Kind}{(a.LeaveType.HasValue ? "/" + a.LeaveType : "")} {a.EffectiveMinutes}min").ToList();
                    dto.AppliedRequests = d.AppliedRequests.Select(a => new PeriodDayAppliedRequestDto { RequestId = a.RequestId, Kind = a.Kind, LeaveType = a.LeaveType, RawMinutes = a.RawMinutes, EffectiveMinutes = a.EffectiveMinutes, Adjustment = RequestAdjustmentDtoMapper.ToDto(RequestAdjustment.Explain(a.RawMinutes, a.EffectiveMinutes, requestPolicies.For(a.Kind, a.LeaveType), a.ChainMinutes, a.FragmentedTime, a.StatedPreferred, a.OutsideShiftMinutes),
                        fragmentedIntervals.TryGetValue(a.RequestId, out var fragmented) ? RequestDayCover.Shown(fragmented, s, d) : null, tz), EffectiveDays = PeriodSummarizer.DayShare(a.EffectiveMinutes, d.Figures.ScheduledMinutes, standardWorkdayMinutes) }).ToList();
                    dto.CorrectionId = d.CorrectionId;
                    dto.HireDayExempt = d.HireDayExempt;
                    dto.LeaveDayExempt = d.LeaveDayExempt;
                    if (d.HasRawFigures) dto.RawFigures = DayFiguresMapper.ToDto(d.RawFigures);
                    if (d.OvertimeDetail is { } ot)
                        dto.OvertimeDetail = new PeriodDayOvertimeDto
                        {
                            Spans = ot.Spans.Select(x => new PeriodDayOvertimeSpanDto { StartLocal = Local(x.Start), EndLocal = Local(x.End) }).ToList(),
                            MeasuredMinutes = ot.MeasuredMinutes, RoundingMinutes = ot.RoundingMinutes, RoundingMode = ot.RoundingMode, DailyCapMinutes = ot.DailyCapMinutes, MinimumMinutes = ot.MinimumMinutes, RoundingToleranceMinutes = ot.RoundingToleranceMinutes, UnpairedPunchCount = ot.UnpairedPunches, WholeDay = ot.WholeDay
                        };
                }
                else
                {
                    dto.Calculated = false;
                    // 还没到的日子说「未到核算时点」；已经过去却晚于打卡数据的，才是缺数据
                    dto.CalculatedReason = closed.Covers(s.Date) ? CalculatedReason.Closed
                        : s.WindowEndUtc > now ? CalculatedReason.NotEnded
                        : punchDataEnd is { } end && s.Date > end ? CalculatedReason.NoPunchData
                        : failed.Contains(s.Date) ? CalculatedReason.Failed
                        : CalculatedReason.NotCalculated;
                }
                if (context != null)
                {
                    var dayPunches = punches.Where(p => p.PunchTimeUtc >= s.WindowStartUtc && p.PunchTimeUtc < s.WindowEndUtc).OrderBy(p => p.PunchTimeUtc).ToList();
                    dto.Punches = ToPunchDtos(dayPunches, voided, context, tz);
                    var nearby = punches.Where(p => (p.PunchTimeUtc < s.WindowStartUtc || p.PunchTimeUtc >= s.WindowEndUtc)
                        && Math.Abs(LocalTime.ToLocalDate(p.PunchTimeUtc, tz).DayNumber - s.Date.DayNumber) <= 1).OrderBy(p => p.PunchTimeUtc).ToList();
                    dto.NearbyPunches = ToPunchDtos(nearby, voided, context, tz);
                    // 同一张单跨多天时每天计入的分钟不同，不能共用一个 DTO 实例
                    var applied = days.TryGetValue(s.Date, out var calculated)
                        ? calculated.AppliedRequests.GroupBy(a => a.RequestId).ToDictionary(g => g.Key, g => g.Sum(a => a.EffectiveMinutes))
                        : new Dictionary<Guid, int>();
                    dto.RequestDetails = requests.Where(r => r.DateFrom <= s.Date && r.DateTo >= s.Date)
                        .Select(r => ForDay(r, applied.TryGetValue(r.Id, out var minutes) ? minutes : null,
                            halfDayTimes.TryGetValue(r.Id, out var times) && times.Days.TryGetValue(s.Date, out var covered) ? covered : null, tz)).ToList();
                    AttachOverlaps(dto.RequestDetails, s, applied, hourly, halfDayTimes, tz);
                    dto.Corrections = corrections.Where(c => c.DateFrom <= s.Date && c.DateTo >= s.Date).ToList();
                }
                if (includeContext)
                {
                    var span = spans.FirstOrDefault(x => x.Covers(s.Date));
                    dto.WeComRuleName = span?.RuleName;
                    dto.WeComRuleGroupId = span != null ? mappings!.Resolve(span.RuleName, s.Date).GroupId : null;
                    var roster = ScheduleGenerator.PickBySource(rosterAssignments.Where(a => a.Source == AssignmentSource.Roster && a.IsActiveOn(s.Date)).ToList());
                    dto.RosterGroupId = roster?.AttendanceGroupId;
                    dto.RosterGroupName = roster != null ? allGroups.GetValueOrDefault(roster.AttendanceGroupId)?.AsOf(s.Date).Name : null;
                    var month = RosterPresence.MonthOf(s.Date);
                    // 花名册组名登记为忽略是 HR 有意不按它分配，与巡检同一口径，不算没对上
                    dto.RosterGroupUnmatched = roster == null && rosterMonths.Contains(month) && employee != null
                        && employee.IsActiveOn(s.Date) && RosterPresence.IsOnRoster(employee, month)
                        && mappings!.Resolve(RosterPresence.RawGroupName(employee, month), month).Outcome != MappingOutcome.Ignored;
                    dto.RosterGroupRawName = dto.RosterGroupUnmatched ? RosterPresence.RawGroupName(employee!, month) : null;
                    dto.AssignedGroupId = s.AttendanceGroupId;
                    dto.AssignedGroupName = s.AttendanceGroupId is { } ag ? allGroups.GetValueOrDefault(ag)?.AsOf(s.Date).Name : null;
                    dto.AssignedSource = s.AssignmentSource;
                }
                list.Add(dto);
            }
            if (context != null && list.Count > 0) AttachActualShifts(list, schedules, days, shifts, punches, context, voided, tz, period.DateFrom);
            result[employeeId] = list;
        }
        return (result, context, tz);
    }

    /// <summary>时刻零碎的请假单的单据时段，折算原因里要给出这一天的起止；没有零碎单就不查。</summary>
    private async Task<Dictionary<Guid, UtcInterval>> LoadFragmentedIntervalsAsync(List<Guid> ids, AttendancePeriod period,
        Dictionary<Guid, Dictionary<DateOnly, AttendanceDay>> daysByEmployee, DayContext? context)
    {
        var fragmentedIds = daysByEmployee.Values.SelectMany(x => x.Values).SelectMany(d => d.AppliedRequests)
            .Where(a => a.FragmentedTime).Select(a => a.RequestId).ToHashSet();
        var result = new Dictionary<Guid, UtcInterval>();
        if (fragmentedIds.Count == 0) return result;
        foreach (var id in fragmentedIds)
            if (context != null && context.HourlyIntervals.TryGetValue(id, out var known)) result[id] = known;
        if (result.Count == fragmentedIds.Count) return result;
        foreach (var l in await _leaves.GetListAsync(null, period.DateFrom, period.DateTo, null, ids))
            if (fragmentedIds.Contains(l.Id) && l.StartUtc is { } start && l.EndUtc is { } end) result[l.Id] = new UtcInterval(start, end);
        return result;
    }

    /// <summary>按整月打卡配对日 / 夜班，挂到每天上。配对输入与核算同一套（补卡方向、校准取代、作废 / 超期 / 未通过的补卡），日夜标签按排班和日结果的班次与打卡不符标志贴；
    /// 已核算的工作日改用核算挑出的上下班卡，打卡视图与当日详情、月报说同一件事。</summary>
    private static void AttachActualShifts(List<EmployeePeriodDayDto> dtos, List<EmployeeDaySchedule> schedules, Dictionary<DateOnly, AttendanceDay> results,
        Dictionary<Guid, Shift> shifts, List<PunchRecord> punches, DayContext context, IReadOnlySet<Guid> voided, TimeZoneInfo tz, DateOnly periodFrom)
    {
        var employeeId = schedules[0].EmployeeId;
        var dropped = PunchPairingFacts.Dropper(voided, context.ExpiredMakeups.GetValueOrDefault(employeeId) ?? new HashSet<Guid>(),
            context.MakeupMinutes.GetValueOrDefault(employeeId) ?? MakeupMinutes.None);
        var pairingDays = schedules.Select(s => (s, s.ShiftId is { } id ? shifts.GetValueOrDefault(id) : null)).ToList();
        var actual = PunchPairingFacts.Shifts(punches, pairingDays, context.MakeupSides, dropped, tz, periodFrom, date => FactsOf(date, results, tz));
        var scheduleOf = schedules.GroupBy(s => s.Date).ToDictionary(g => g.Key, g => g.First());
        foreach (var day in dtos)
        {
            if (!actual.TryGetValue(day.Date, out var paired)) continue;
            var shift = paired;
            if (results.TryGetValue(day.Date, out var result) && scheduleOf.TryGetValue(day.Date, out var schedule))
            {
                var facts = FactsOf(day.Date, results, tz);
                var free = schedule.ShiftId is { } shiftId && shifts.GetValueOrDefault(shiftId)?.AsOf(day.Date).Type == ShiftType.Free;
                var segments = result.Segments.OrderBy(x => x.Index)
                    .Select(x => (In: x.CheckInUtc is { } i ? LocalTime.ToLocal(i, tz) : (DateTime?)null, Out: x.CheckOutUtc is { } o ? LocalTime.ToLocal(o, tz) : (DateTime?)null))
                    .ToList();
                shift = CalculatedShiftView.Apply(paired, segments, schedule.Kind == DayKind.ScheduledWorkday, free, facts.ShiftMismatch, facts.ScheduledCrossesMidnight);
            }
            day.ActualShift = new ActualShiftDto
            {
                Label = shift.Label,
                StartLocal = shift.Start?.ToString("HH:mm"),
                EndLocal = shift.End?.ToString("HH:mm"),
                EndDayOffset = shift.End is { } end ? DateOnly.FromDateTime(end).DayNumber - day.Date.DayNumber : 0,
                Unpaired = shift.Unpaired.Select(u => new UnpairedPunchDto { AtLocal = u.AtLocal, Side = u.Side }).ToList()
            };
        }
    }

    /// <summary>排的班跨不跨零点看当天最后一段的计划下班；没算出日结果就不知道。</summary>
    private static (bool? ScheduledCrossesMidnight, bool ShiftMismatch) FactsOf(DateOnly date, Dictionary<DateOnly, AttendanceDay> results, TimeZoneInfo tz)
    {
        if (!results.TryGetValue(date, out var day)) return (null, false);
        var last = day.Segments.OrderBy(x => x.Index).LastOrDefault();
        bool? crosses = last == null ? null : LocalTime.ToLocalDate(last.PlannedEndUtc, tz) > date;
        return (crosses, day.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch));
    }

    private static List<PeriodDayPunchDto> ToPunchDtos(List<PunchRecord> punches, IReadOnlySet<Guid> voided, DayContext context, TimeZoneInfo tz)
    {
        // 与核算同一口径：HR 作废的卡不参与判断谁被校准取代
        var superseded = CalibrationSupersede.Resolve(punches.Where(p => !voided.Contains(p.Id)));
        return punches.Select(p => new PeriodDayPunchDto { Id = p.Id, AtLocal = LocalTime.ToLocal(p.PunchTimeUtc, tz), Source = p.Source, IsApiSynced = p.IsApiSynced, Kind = p.Kind, Voided = voided.Contains(p.Id), WeComMark = p.WeComMark, Superseded = superseded.Contains(p.Id), Side = SideOf(p, context) })
            .ToList();
    }

    private static PunchType? SideOf(PunchRecord punch, DayContext context) => punch.Source switch
    {
        PunchSource.WeCom => punch.WeComSide,
        PunchSource.Makeup => context.MakeupSides.TryGetValue(punch.Id, out var side) ? side : null,
        _ => null,
    };

    private sealed class DayContext
    {
        public Dictionary<Guid, List<PunchRecord>> Punches = new();
        public List<MakeupRequest> Makeups = new();
        public Dictionary<Guid, PunchType> MakeupSides = new();
        public Dictionary<Guid, MakeupMinutes> MakeupMinutes = new();
        public Dictionary<Guid, IReadOnlySet<Guid>> ExpiredMakeups = new();
        public Dictionary<Guid, List<PeriodDayRequestDto>> Requests = new();
        public Dictionary<Guid, HalfDayTimes> HalfDayTimes = new();
        public Dictionary<Guid, UtcInterval> HourlyIntervals = new();
        public Dictionary<Guid, List<CorrectionDto>> Corrections = new();
        public Dictionary<Guid, IReadOnlySet<Guid>> Voided = new();
        public Dictionary<Guid, List<EmployeeRuleSpan>> Spans = new();
        public Dictionary<Guid, List<EmployeeAssignment>> Assignments = new();
        public Dictionary<Guid, Employee> Employees = new();
        public List<DateOnly> RosterMonths = new();
        public RuleGroupMappingSet? Mappings;
        public Dictionary<Guid, AttendanceGroup> Groups = new();
    }

    // 状态传 null：复核要看到被驳回 / 审批中 / 已撤销的单，不只是核算采用的那几张
    private async Task<List<PeriodDayRequestDto>> LoadRequestsAsync(List<Guid> ids, AttendancePeriod period, TimeZoneInfo tz, Dictionary<Guid, UtcInterval> hourlyIntervals)
    {
        var requests = new List<PeriodDayRequestDto>();
        var leaves = await _leaves.GetListAsync(null, period.DateFrom, period.DateTo, null, ids);
        var outings = await _outings.GetListAsync(null, period.DateFrom, period.DateTo, null, ids);
        requests.AddRange(leaves.Select(r => ToDto(r, tz)));
        requests.AddRange(outings.Select(r => ToDto(r, tz)));
        foreach (var l in leaves.Where(l => l.Granularity == RequestGranularity.Hourly))
            hourlyIntervals[l.Id] = new UtcInterval(l.StartUtc!.Value, l.EndUtc!.Value);
        foreach (var o in outings) hourlyIntervals[o.Id] = new UtcInterval(o.StartUtc, o.EndUtc);
        requests.AddRange((await _trips.GetListAsync(null, period.DateFrom, period.DateTo, null, ids)).Select(r => ToDto(r, tz)));
        var creators = await _userNames.ResolveAsync(requests.Where(r => r.CreatorId.HasValue).Select(r => r.CreatorId!.Value));
        foreach (var r in requests.Where(r => r.CreatorId.HasValue)) r.CreatorName = creators.GetValueOrDefault(r.CreatorId!.Value);
        return requests.OrderBy(r => r.DateFrom).ThenBy(r => r.Kind).ToList();
    }

    private async Task<Dictionary<Guid, HalfDayTimes>> ResolveHalfDayTimesAsync(List<PeriodDayRequestDto> requests, TimeZoneInfo tz)
    {
        var halfDayTimes = await _halfDayTimes.ResolveAsync(requests
            .Where(r => r.Granularity == RequestGranularity.HalfDay && r.StartPart.HasValue && r.EndPart.HasValue)
            .Select(r => new HalfDaySpan(r.Id, r.EmployeeId, r.Kind, r.LeaveType, r.DateFrom, r.DateTo, r.StartPart!.Value, r.EndPart!.Value)).ToList());
        foreach (var r in requests)
        {
            if (!halfDayTimes.TryGetValue(r.Id, out var times)) continue;
            r.ResolvedStartLocal = times.StartUtc is { } start ? LocalTime.ToLocal(start, tz) : null;
            r.ResolvedEndLocal = times.EndUtc is { } end ? LocalTime.ToLocal(end, tz) : null;
        }
        return halfDayTimes;
    }

    private async Task<DayContext> LoadContextAsync(List<Guid> ids, AttendancePeriod period, Dictionary<Guid, List<EmployeeDaySchedule>> schedulesByEmployee, bool full, TimeZoneInfo tz)
    {
        var ctx = new DayContext();
        var windows = schedulesByEmployee.Values.SelectMany(s => s).ToList();
        if (windows.Count > 0)
        {
            // 窗口之间可能有空档、第一天的窗口也未必从零点起：按实际打卡看日夜班要整天的卡，取窗口与周期整天的并集。
            // 前后再多取一天：与核算配对同一范围（最后一晚的夜班下班卡在次日早上，取不到就配不上对），首末两天也要列出前后一天的卡
            var from = new[] { windows.Min(s => s.WindowStartUtc), LocalTime.ToUtc(period.DateFrom, TimeSpan.Zero, tz) }.Min().AddDays(-1);
            var to = new[] { windows.Max(s => s.WindowEndUtc), LocalTime.ToUtc(period.DateTo.AddDays(1), TimeSpan.Zero, tz) }.Max().AddDays(1);
            ctx.Punches = (await _punches.GetListByEmployeesAsync(ids, from, to))
                .GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
        }
        // 打卡窗口会跨出周期一天，补卡单也要多取一天
        var makeups = ctx.Makeups = await _makeups.GetListAsync(null, period.DateFrom.AddDays(-1), period.DateTo.AddDays(1), null, ids);
        ctx.MakeupSides = makeups.Where(m => m.CreatedPunchRecordId.HasValue && m.PunchType.HasValue)
            .GroupBy(m => m.CreatedPunchRecordId!.Value).ToDictionary(g => g.Key, g => g.First().PunchType!.Value);
        // 未通过与超期的补卡对应的卡，核算配对前就剔掉；这里同样剔掉，日夜标签才与核算看到同一批卡
        var cutoffs = await _cutoffs.BuildAsync(period.DateFrom.AddDays(-1), period.DateTo.AddDays(1));
        foreach (var byEmployee in makeups.GroupBy(m => m.EmployeeId))
        {
            ctx.MakeupMinutes[byEmployee.Key] = MakeupMinutes.From(byEmployee);
            if (cutoffs.IsEnabled && ctx.Punches.TryGetValue(byEmployee.Key, out var employeePunches))
                ctx.ExpiredMakeups[byEmployee.Key] = ExpiredMakeupFilter.Resolve(byEmployee.Where(m => m.Status == ImportedRequestStatus.Approved).ToList(), employeePunches, cutoffs.CutoffUtcFor);
        }

        // 只要打卡时仍要取生效中的纠正：被作废的卡不能出现在最早 / 最晚打卡里。多取期末次日，那天作废的卡也不参与配对；各天只列自己日期上的纠正
        var corrections = (await _corrections.GetListInRangeAsync(period.DateFrom, period.DateTo.AddDays(1), activeOnly: !full)).Where(c => ids.Contains(c.EmployeeId)).ToList();
        if (full)
        {
            var requests = await LoadRequestsAsync(ids, period, tz, ctx.HourlyIntervals);
            ctx.HalfDayTimes = await ResolveHalfDayTimesAsync(requests, tz);
            ctx.Requests = requests.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());

            var dtos = await _presenter.ToDtosAsync(corrections, includeEmployee: false);
            ctx.Corrections = dtos.GroupBy(c => c.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());

            ctx.Spans = (await _ruleSpans.GetListByEmployeesInRangeAsync(ids, period.DateFrom, period.DateTo))
                .GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
            ctx.Assignments = (await _assignments.GetListByEmployeesInRangeAsync(ids, period.DateFrom, period.DateTo))
                .GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
            ctx.Employees = (await _employees.GetListByIdsAsync(ids)).ToDictionary(e => e.Id);
            // 花名册组可能不在当天排班的组里（分配没走花名册），要按全量取，不能只取排班用到的那几个
            ctx.Groups = (await _groups.GetListAsync()).ToDictionary(g => g.Id);
            ctx.RosterMonths = await _batches.GetHrRosterMonthsAsync(RosterPresence.MonthOf(period.DateFrom), period.DateTo);
            ctx.Mappings = await _ruleMatcher.LoadAsync();
        }
        foreach (var byEmployee in corrections.Where(c => c.Status == CorrectionStatus.Active).GroupBy(c => c.EmployeeId))
            ctx.Voided[byEmployee.Key] = (await _effects.ResolveAsync(byEmployee.Key, byEmployee.ToList())).VoidedPunchIds;
        return ctx;
    }

    /// <summary>当天被核算采用的申请之间的重叠，归属与核算扣重叠同一口径。按小时的单收到当天窗口内，按半天的用换算到班次上的时段。</summary>
    private static void AttachOverlaps(List<PeriodDayRequestDto> requests, EmployeeDaySchedule s, Dictionary<Guid, int> applied,
        Dictionary<Guid, UtcInterval> hourly, Dictionary<Guid, HalfDayTimes> halfDayTimes, TimeZoneInfo tz)
    {
        var covers = new List<RequestCover>();
        foreach (var r in requests.Where(r => applied.ContainsKey(r.Id)))
        {
            var cover = hourly.TryGetValue(r.Id, out var h) ? RequestDayCover.Hourly(h, s)
                : halfDayTimes.TryGetValue(r.Id, out var times) && times.Days.TryGetValue(s.Date, out var day) ? day
                : (UtcInterval?)null;
            if (cover is { IsEmpty: false } c) covers.Add(new RequestCover(r.Id, r.Kind, IntervalSet.Of(c)));
        }
        var byId = requests.ToDictionary(r => r.Id);
        foreach (var o in RequestOverlaps.Resolve(covers))
        {
            var (start, end) = (LocalTime.ToLocal(o.Span.Start, tz), LocalTime.ToLocal(o.Span.End, tz));
            byId[o.CountedId].Overlaps.Add(new PeriodDayRequestOverlapDto { OtherRequestId = o.DroppedId, OtherKind = byId[o.DroppedId].Kind, StartLocal = start, EndLocal = end, Counted = true });
            byId[o.DroppedId].Overlaps.Add(new PeriodDayRequestOverlapDto { OtherRequestId = o.CountedId, OtherKind = byId[o.CountedId].Kind, StartLocal = start, EndLocal = end, Counted = false });
        }
    }

    private static PeriodDayRequestDto ToDto(ImportedRequestBase request, TimeZoneInfo tz)
    {
        var dto = new PeriodDayRequestDto
        {
            Id = request.Id, EmployeeId = request.EmployeeId, Status = request.Status, Reason = request.Reason, ApprovalComment = request.ApprovalComment,
            ExternalRecordId = request.ExternalRecordId, Manual = request.CorrectionId.HasValue,
            // 企微来的单的创建人只是当时点导入的人，不是这张单的来历，不给
            CreatorId = request.CorrectionId.HasValue ? request.CreatorId : null,
            CreatedLocal = request.CorrectionId.HasValue ? LocalTime.ToLocal(request.CreationTime, tz) : null
        };
        switch (request)
        {
            case LeaveRequest l:
                dto.Kind = RequestKind.Leave; dto.LeaveType = l.LeaveType; dto.DateFrom = l.DateFrom; dto.DateTo = l.DateTo; dto.StatedText = l.StatedText;
                dto.Granularity = l.Granularity; dto.StartPart = l.StartPart; dto.EndPart = l.EndPart;
                dto.StartLocal = l.StartUtc is { } ls ? LocalTime.ToLocal(ls, tz) : null; dto.EndLocal = l.EndUtc is { } le ? LocalTime.ToLocal(le, tz) : null;
                break;
            case OutingRequest o:
                dto.Kind = RequestKind.Outing; dto.DateFrom = o.DateFrom; dto.DateTo = o.DateTo; dto.StatedText = o.StatedText;
                dto.Granularity = RequestGranularity.Hourly; dto.StartLocal = LocalTime.ToLocal(o.StartUtc, tz); dto.EndLocal = LocalTime.ToLocal(o.EndUtc, tz);
                break;
            case BusinessTripRequest t:
                dto.Kind = RequestKind.BusinessTrip; dto.DateFrom = t.DateFrom; dto.DateTo = t.DateTo; dto.StatedText = t.StatedText;
                dto.Granularity = RequestGranularity.HalfDay; dto.StartPart = t.StartPart; dto.EndPart = t.EndPart;
                break;
        }
        return dto;
    }

    private static PeriodDayRequestDto ForDay(PeriodDayRequestDto r, int? effectiveMinutes, UtcInterval? covered, TimeZoneInfo tz) => new()
    {
        Id = r.Id, EmployeeId = r.EmployeeId, Kind = r.Kind, LeaveType = r.LeaveType, Status = r.Status, DateFrom = r.DateFrom, DateTo = r.DateTo,
        StatedText = r.StatedText, Reason = r.Reason, ApprovalComment = r.ApprovalComment, ExternalRecordId = r.ExternalRecordId, Manual = r.Manual,
        CreatorId = r.CreatorId, CreatorName = r.CreatorName, CreatedLocal = r.CreatedLocal,
        Granularity = r.Granularity, StartLocal = r.StartLocal, EndLocal = r.EndLocal, StartPart = r.StartPart, EndPart = r.EndPart,
        ResolvedStartLocal = r.ResolvedStartLocal, ResolvedEndLocal = r.ResolvedEndLocal,
        DayStartLocal = covered is { } c ? LocalTime.ToLocal(c.Start, tz) : null, DayEndLocal = covered is { } d ? LocalTime.ToLocal(d.End, tz) : null,
        EffectiveMinutes = effectiveMinutes
    };
}
