using Volo.Abp.Domain.ChangeTracking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Threading;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class PeriodSummaryAppService : AttendanceAppService, IPeriodSummaryAppService
{
    private readonly PeriodManager _manager;
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeRepository _employees;
    private readonly IRecalculationRunRepository _runs;
    private readonly EmployeePeriodDaysBuilder _daysBuilder;
    private readonly PeriodEmployeeScope _scope;
    private readonly OffSchedulePunchDayCounter _offSchedule;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IWeComRawPunchRowRepository _rawRows;
    private readonly WeComLiveRecordsReader _liveRecords;
    private readonly WeComConnectionReader _connections;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IMakeupRequestRepository _makeups;
    private readonly ICancellationTokenProvider _cancellationTokenProvider;

    public PeriodSummaryAppService(PeriodManager manager, IEmployeePeriodSummaryRepository summaries, IEmployeeDayScheduleRepository schedules, IAttendanceDayRepository days,
        IEmployeeRepository employees, IRecalculationRunRepository runs, EmployeePeriodDaysBuilder daysBuilder,
        PeriodEmployeeScope scope, OffSchedulePunchDayCounter offSchedule, IAttendanceGroupRepository groups, IWeComRawPunchRowRepository rawRows,
        WeComLiveRecordsReader liveRecords, WeComConnectionReader connections, ITenantTimeZoneProvider tenantTimeZone,
        ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups,
        ICancellationTokenProvider cancellationTokenProvider)
    {
        _cancellationTokenProvider = cancellationTokenProvider;
        _liveRecords = liveRecords; _connections = connections; _tenantTimeZone = tenantTimeZone; _leaves = leaves; _outings = outings; _trips = trips; _makeups = makeups;
        _manager = manager; _summaries = summaries; _schedules = schedules; _days = days; _employees = employees;
        _runs = runs; _daysBuilder = daysBuilder; _scope = scope; _offSchedule = offSchedule; _groups = groups; _rawRows = rawRows;
    }

    public virtual async Task<EmployeePeriodSummaryListResultDto> GetListAsync(string code, GetPeriodSummaryListInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var employeeIds = IntersectEmployeeScopes(
            await ResolveEmployeeFilterAsync(period, input),
            await ResolveKeywordEmployeeIdsAsync(input.Filter));

        var query = new PeriodSummaryQuery
        {
            PeriodId = period.Id, From = period.DateFrom, To = period.DateTo, EmployeeIds = employeeIds,
            OnlyWithIssues = input.OnlyWithIssues, OnlyUnreviewed = input.OnlyUnreviewed
        };
        var count = await _summaries.GetCountAsync(query);
        var rows = await _summaries.GetPagedListAsync(query, input.Sorting, input.SkipCount, input.MaxResultCount);
        var dtos = ObjectMapper.Map<List<EmployeePeriodSummary>, List<EmployeePeriodSummaryDto>>(rows);
        var employees = (await _employees.GetListByIdsAsync(rows.Select(r => r.EmployeeId).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        var offSchedule = rows.Count == 0 ? new Dictionary<Guid, int>() : await _offSchedule.CountAsync(period, rows.Select(r => r.EmployeeId).ToList());
        foreach (var dto in dtos)
        {
            if (employees.TryGetValue(dto.EmployeeId, out var e)) { dto.EmployeeNo = e.EmployeeNo; dto.EmployeeName = e.Name; dto.WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom); }
            dto.IsSnapshot = true;
            dto.OffSchedulePunchDays = offSchedule.GetValueOrDefault(dto.EmployeeId);
        }
        return new EmployeePeriodSummaryListResultDto(count, dtos);
    }

    public virtual async Task<PagedResultDto<PeriodDayFactDto>> GetDayFactsAsync(string code, GetPeriodDayFactsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var departmentIds = input.DepartmentId.HasValue ? new List<Guid> { input.DepartmentId.Value } : new List<Guid>();
        var scope = await _scope.ResolveAsync(period, departmentIds, input.IncludeSubDepartments, input.AttendanceGroupId);
        // 范围内没有日结果的人不计入人数、也不占页位，否则 totalCount 与页内容对不上
        var candidates = await _days.GetEmployeeIdsWithDaysAsync(period.DateFrom, period.DateTo);
        if (scope != null) candidates = candidates.Intersect(scope).ToList();
        if (input.EmployeeIds.Count > 0) candidates = candidates.Intersect(input.EmployeeIds).ToList();

        var ordered = candidates.Distinct().OrderBy(id => id).ToList();
        var pageIds = ordered.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
        if (pageIds.Count == 0) return new PagedResultDto<PeriodDayFactDto>(ordered.Count, new List<PeriodDayFactDto>());

        var days = await _days.GetListByEmployeesAsync(pageIds, period.DateFrom, period.DateTo);
        var accounts = (await _employees.GetListByIdsAsync(pageIds, includeDetails: true))
            .ToDictionary(e => e.Id, e => e.FindExternalId(ExternalIdProvider.WeCom));
        var owners = await _manager.ResolveOwnersAsync(period, pageIds);
        var decidedBy = new Dictionary<(Guid, DateOnly), ScheduleDecidedBy>();
        foreach (var s in await _schedules.GetListByEmployeesAsync(pageIds, period.DateFrom, period.DateTo)) decidedBy[(s.EmployeeId, s.Date)] = s.DecidedBy;

        var items = days.OrderBy(d => d.EmployeeId).ThenBy(d => d.Date).Select(d =>
        {
            var segments = d.Segments.OrderBy(s => s.Index).ToList();
            return new PeriodDayFactDto
            {
                EmployeeId = d.EmployeeId, WeComAccount = accounts.GetValueOrDefault(d.EmployeeId), DepartmentName = owners[d.EmployeeId].DepartmentName,
                Date = d.Date, Kind = d.Kind, SettlementMode = d.SettlementMode, AttendanceGroupId = d.AttendanceGroupId, ShiftId = d.ShiftId,
                DecidedBy = decidedBy.TryGetValue((d.EmployeeId, d.Date), out var by) ? by : null,
                ScheduledMinutes = d.Figures.ScheduledMinutes, PunchCount = d.Figures.PunchCount,
                PlannedStartUtc = segments.FirstOrDefault()?.PlannedStartUtc, PlannedEndUtc = segments.LastOrDefault()?.PlannedEndUtc,
                ExpectedStartUtc = segments.FirstOrDefault()?.ExpectedStartUtc, ExpectedEndUtc = segments.LastOrDefault()?.ExpectedEndUtc,
                FirstCheckInUtc = segments.Where(s => s.CheckInUtc.HasValue).Select(s => s.CheckInUtc).Min(),
                LastCheckOutUtc = segments.Where(s => s.CheckOutUtc.HasValue).Select(s => s.CheckOutUtc).Max(),
                IssueFlags = d.Figures.IssueFlags, LateMinutes = d.Figures.LateMinutes, EarlyLeaveMinutes = d.Figures.EarlyLeaveMinutes, AbsentMinutes = d.Figures.AbsentMinutes,
                LeaveMinutes = d.Figures.LeaveMinutes, OutingMinutes = d.Figures.OutingMinutes, BusinessTripMinutes = d.Figures.BusinessTripMinutes,
                Corrected = d.CorrectionId.HasValue
            };
        }).ToList();
        return new PagedResultDto<PeriodDayFactDto>(ordered.Count, items);
    }

    public virtual async Task<EmployeeWeComRecordsDto> GetEmployeeWeComRecordsAsync(string code, Guid employeeId)
    {
        var period = await _manager.GetRequiredAsync(code);
        var employee = await _employees.GetAsync(employeeId);
        var account = employee.FindExternalId(ExternalIdProvider.WeCom);
        var dto = new EmployeeWeComRecordsDto { WeComAccount = account };
        if (account == null) return dto;

        var zone = await _tenantTimeZone.GetAsync();
        if (WeComLiveQuery.Range(period.DateFrom, period.DateTo, LocalTime.ToLocalDate(Clock.Now, zone)) is { } range)
        {
            var live = await _liveRecords.ReadAsync(await _connections.ReadAsync(), await ToLivePersonAsync(period, employee, account),
                await RequestTextAsync(employeeId, range.From, range.To, zone), range.From, range.To, _cancellationTokenProvider.Token);
            if (live.Source == WeComRecordsSource.Live)
            {
                (dto.Source, dto.QueriedAtUtc) = (WeComRecordsSource.Live, live.QueriedAtUtc);
                (dto.Summary, dto.Detail) = (ToDto(live.Summary!), ToDto(live.Detail!));
                return dto;
            }
            (dto.UnavailableReason, dto.UnavailableMessage) = (live.Reason, live.Message);
        }

        var rows = await _rawRows.GetListAsync(account, period.DateFrom, period.DateTo);
        dto.Summary = ToDto(WeComRawTable.From(rows.Where(r => r.Sheet == WeComRawSheet.Summary)));
        dto.Detail = ToDto(WeComRawTable.From(rows.Where(r => r.Sheet == WeComRawSheet.Detail)));
        return dto;
    }

    private async Task<WeComLivePerson> ToLivePersonAsync(AttendancePeriod period, Employee employee, string account)
    {
        var owner = (await _manager.ResolveOwnersAsync(period, new[] { employee.Id }))[employee.Id];
        return new WeComLivePerson(employee.Name, account, owner.DepartmentName, employee.Title, employee.EmployeeNo);
    }

    private async Task<IReadOnlyDictionary<DateOnly, string>> RequestTextAsync(Guid employeeId, DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        static bool Counts(ImportedRequestBase r) => r.Status is ImportedRequestStatus.Approved or ImportedRequestStatus.Pending;
        var lines = new List<WeComLiveRequestLine>();
        lines.AddRange((await _leaves.GetListAsync(employeeId, from, to, null)).Where(Counts).OrderBy(r => r.DateFrom).Select(r => WeComLiveRequestText.Of(r, zone)));
        lines.AddRange((await _outings.GetListAsync(employeeId, from, to, null)).Where(Counts).OrderBy(r => r.DateFrom).Select(r => WeComLiveRequestText.Of(r, zone)));
        lines.AddRange((await _trips.GetListAsync(employeeId, from, to, null)).Where(Counts).OrderBy(r => r.DateFrom).Select(r => WeComLiveRequestText.Of(r, zone)));
        lines.AddRange((await _makeups.GetListAsync(employeeId, from, to, null)).Where(Counts).OrderBy(r => r.Date).Select(r => WeComLiveRequestText.Of(r, zone)));
        return WeComLiveRequestText.ByDay(lines, from, to);
    }

    private static WeComRawTableDto ToDto(WeComRawTable table) => new()
    {
        Columns = table.Columns.Select(c => new WeComRawColumnDto { Group = c.Group, Name = c.Name }).ToList(),
        Rows = table.Rows.Select(r => new WeComRawRowDto { Date = r.Date, Cells = r.Cells.Select(c => new WeComRawCellDto { Value = c?.Value, Tone = c?.Tone, Link = c?.Link }).ToList() }).ToList()
    };

    // 只读组装 DTO：一个月的排班、日结果、打卡都读进来，不需要 EF 跟踪
    [DisableEntityChangeTracking]
    public virtual async Task<EmployeePeriodViewDto> GetEmployeeAsync(string code, Guid employeeId)
    {
        var period = await _manager.GetRequiredAsync(code);
        var employee = await _employees.GetAsync(employeeId);

        EmployeePeriodSummaryDto? summaryDto = null;
        (SummaryFigures Figures, IReadOnlyDictionary<LeaveType, decimal> LeaveDays)? sheetInput = null;
        // 只有已封账周期才读落库快照；Open/Reopened 周期排班或打卡随时可能变化，快照会失真，一律现算不落库
        if (period.IsClosed)
        {
            var existing = await _summaries.FindAsync(period.Id, employeeId);
            if (existing != null)
            {
                summaryDto = ObjectMapper.Map<EmployeePeriodSummary, EmployeePeriodSummaryDto>(existing);
                sheetInput = (existing.Figures, existing.LeaveByType.ToDictionary(x => x.LeaveType, x => x.Days));
            }
        }
        var isSnapshot = summaryDto != null;
        var schedules = await _schedules.GetListAsync(employeeId, period.DateFrom, period.DateTo);
        var days = await _days.GetListAsync(employeeId, period.DateFrom, period.DateTo);
        if (summaryDto == null)
        {
            var (live, liveInput) = await SummarizeLiveAsync(period, employeeId, employee.PayType, employee.LaborEntity, schedules, days);
            summaryDto = live;
            sheetInput = liveInput;
        }
        if (sheetInput is { } input && summaryDto.SettlementMode != SettlementMode.Manual)
            summaryDto.ReportFigures = ToReportFigures(summaryDto.PayType, input.Figures, input.LeaveDays,
                await _manager.StandardWorkdayMinutesForAsync(period), await LazyServiceProvider.LazyGetRequiredService<LateEarlyPenaltyReader>().GetAsync());
        summaryDto.EmployeeNo = employee.EmployeeNo; summaryDto.EmployeeName = employee.Name; summaryDto.WeComAccount = employee.FindExternalId(ExternalIdProvider.WeCom);
        // 快照行自带汇总当时的部门与组；现算没有快照可读，按当前归属补
        if (!isSnapshot)
        {
            var owner = (await _manager.ResolveOwnersAsync(period, new[] { employeeId }))[employeeId];
            summaryDto.DepartmentName = owner.DepartmentName; summaryDto.AttendanceGroupName = owner.AttendanceGroupName;
        }
        summaryDto.IsSnapshot = isSnapshot;
        var offDays = await OffScheduleDaysAsync(period, employeeId);
        summaryDto.OffSchedulePunchDays = offDays.Count;

        // 人工核算的人没有日结果，逐日明细里不列，否则整月显示「未核算」像漏算
        var detail = summaryDto.SettlementMode == SettlementMode.Manual
            ? new EmployeePeriodDetail(new List<EmployeePeriodDayDto>(), new List<PeriodDayRequestDto>(), new List<PeriodMakeupRequestDto>())
            : await _daysBuilder.BuildDetailAsync(employeeId, period, await _runs.GetLatestOverlappingAsync(period.DateFrom, period.DateTo), schedules, days);

        foreach (var day in detail.Days)
            if (offDays.TryGetValue(day.Date, out var off)) day.OffSchedule = off;
        if (detail.Days.Count > 0) await FillWeComNoRecordAsync(period, employeeId, detail.Days);

        var overtimeReview = LazyServiceProvider.LazyGetRequiredService<OvertimeReviewLoader>();
        if (detail.Days.Count > 0)
        {
            var reviews = (await overtimeReview.LoadAsync(new[] { employeeId }, period.DateFrom, period.DateTo, days)).ToDictionary(r => r.Date);
            foreach (var day in detail.Days)
                if (reviews.TryGetValue(day.Date, out var r))
                    day.OvertimeReview = new PeriodDayOvertimeReviewDto
                    {
                        RequestedMinutes = r.Request?.StatedMinutes, SystemMinutes = r.SystemMinutes, EffectiveMinutes = r.Verdict.EffectiveMinutes,
                        Confirmed = r.Verdict.Confirmed, Comparison = r.Verdict.Comparison, Basis = r.Verdict.Confirmed ? r.Decision?.Basis : null
                    };
        }

        return new EmployeePeriodViewDto
        {
            Period = ObjectMapper.Map<AttendancePeriod, PeriodDto>(period),
            Summary = summaryDto,
            IsSnapshot = isSnapshot,
            Employment = new EmploymentDto
            {
                HireDate = employee.HireDate, LeaveDate = employee.LeaveDate, Status = employee.Status, IsLeaveInferred = employee.IsLeaveInferred,
                Spans = employee.Employments.Where(s => (s.HireDate == null || s.HireDate <= period.DateTo) && (s.LeaveDate == null || s.LeaveDate >= period.DateFrom))
                    .Select(s => new EmploymentSpanDto { HireDate = s.HireDate, LeaveDate = s.LeaveDate }).ToList()
            },
            Days = detail.Days,
            Requests = detail.Requests,
            Makeups = detail.Makeups
        };
    }

    /// <summary>数字卡与这个人所在的 HR 版式表同一算法：月薪（含未标计薪方式）走月薪表，普工计时、计时、计件走一线表。</summary>
    internal static EmployeeReportFiguresDto ToReportFigures(PayType? payType, SummaryFigures figures, IReadOnlyDictionary<LeaveType, decimal> leaveDays,
        int standardWorkdayMinutes, LateEarlyPenalty? penalty)
    {
        if (payType is PayType.GeneralHourly or PayType.Hourly or PayType.Piece)
        {
            var sheet = FrontlineSheetCalculator.Calculate(payType.Value, figures, leaveDays, standardWorkdayMinutes,
                penalty?.DaysFor(figures.LateMinutes, figures.EarlyLeaveMinutes) ?? 0m);
            return new EmployeeReportFiguresDto
            {
                Sheet = payType.Value, ScheduledDays = sheet.Scheduled, ActualDays = sheet.Actual, AbsenceDays = sheet.Absence,
                WeekdayScheduledDays = sheet.WeekdayScheduled, WeekdayActualDays = sheet.WeekdayActual, WeekdayAbsenceDays = sheet.WeekdayAbsence,
                AttendanceRate = sheet.AttendanceRate, AttendanceRateNumerator = sheet.RateNumerator, NormalHours = sheet.NormalHours, PenaltyDays = sheet.PenaltyDays
            };
        }
        var monthly = MonthlySheetCalculator.Calculate(figures, penalty);
        return new EmployeeReportFiguresDto
        {
            Sheet = PayType.Monthly, ScheduledDays = monthly.Scheduled, ActualDays = monthly.Actual, TotalDays = monthly.Total,
            AbsenceDays = monthly.Absence, AttendanceRateNumerator = monthly.Total, PenaltyDays = monthly.PenaltyDays
        };
    }

    private async Task<(EmployeePeriodSummaryDto Summary, (SummaryFigures Figures, IReadOnlyDictionary<LeaveType, decimal> LeaveDays)? SheetInput)> SummarizeLiveAsync(AttendancePeriod period, Guid employeeId, PayType? payType, string? laborEntity, List<EmployeeDaySchedule> schedules, List<AttendanceDay> days)
    {
        var mode = (await _manager.ResolveSettlementModesAsync(schedules)).GetValueOrDefault(employeeId);
        // 人工核算的人没有日结果可算，现算也只给一行标记，数字留零
        if (mode == SettlementMode.Manual)
            return (new EmployeePeriodSummaryDto { PeriodId = period.Id, EmployeeId = employeeId, SettlementMode = SettlementMode.Manual, PayType = payType, LaborEntity = laborEntity }, null);
        var standard = await _manager.StandardWorkdayMinutesForAsync(period);
        var result = PeriodSummarizer.Summarize(new SummaryInput(schedules, days, standard, (await _manager.GetAttendanceCreditRulesAsync()).For(payType),
            PeriodManager.NotEmployedOf(await _manager.GetNotEmployedDayKindsAsync(period, new[] { employeeId }), employeeId),
            PeriodManager.GroupPatternOf(await _manager.GetGroupPatternKindsAsync(schedules), employeeId),
            PeriodManager.ReviewedOvertimeOf(await LazyServiceProvider.LazyGetRequiredService<OvertimeReviewLoader>().GetEffectiveMinutesAsync(new[] { employeeId }, period.DateFrom, period.DateTo, days), employeeId)));
        var dto = new EmployeePeriodSummaryDto
        {
            PeriodId = period.Id, EmployeeId = employeeId, SettlementMode = mode, PayType = payType, LaborEntity = laborEntity,
            WeekdayScheduledDays = result.Figures.WeekdayScheduledDays, WeekdayActualWorkDays = result.Figures.WeekdayActualWorkDays, WeekdayTotalAttendanceDays = result.Figures.WeekdayTotalAttendanceDays,
            ScheduledDays = result.Figures.ScheduledDays, CalculatedDays = result.Figures.CalculatedDays, IssueDays = result.Figures.IssueDays, ShiftMismatchPendingDays = result.Figures.ShiftMismatchPendingDays, PublicHolidayDays = result.Figures.PublicHolidayDays, CreditedLeaveDays = result.Figures.CreditedLeaveDays, TotalAttendanceDays = result.Figures.TotalAttendanceDays, NotEmployedDays = result.Figures.NotEmployedDays, ScheduleAdjustmentDays = result.Figures.ScheduleAdjustmentDays, PaidRestDays = result.Figures.PaidRestDays, TotalWorkMinutes = result.Figures.TotalWorkMinutes, OvertimeMinutes = result.Figures.OvertimeMinutes,
            WeekdayOvertimeMinutes = result.Figures.WeekdayOvertimeMinutes, SaturdayOvertimeMinutes = result.Figures.SaturdayOvertimeMinutes, SundayOvertimeMinutes = result.Figures.SundayOvertimeMinutes,
            AbsentMinutes = result.Figures.AbsentMinutes, AbsentDays = result.Figures.AbsentDays, LeaveMinutes = result.Figures.LeaveMinutes, LeaveDays = result.Figures.LeaveDays,
            OutingMinutes = result.Figures.OutingMinutes, OutingDays = result.Figures.OutingDays, BusinessTripMinutes = result.Figures.BusinessTripMinutes, BusinessTripDays = result.Figures.BusinessTripDays,
            ActualWorkDays = result.Figures.ActualWorkDays, LateCount = result.Figures.LateCount, LateMinutes = result.Figures.LateMinutes, EarlyLeaveCount = result.Figures.EarlyLeaveCount, EarlyLeaveMinutes = result.Figures.EarlyLeaveMinutes,
            MissingCheckInCount = result.Figures.MissingCheckInCount, MissingCheckOutCount = result.Figures.MissingCheckOutCount, MakeupCount = result.Figures.MakeupCount,
            LeaveByType = result.LeaveByType.Select(x => new LeaveByTypeDto { LeaveType = x.LeaveType, Minutes = x.Minutes, Days = x.Days }).ToList()
        };
        return (dto, (result.Figures, result.LeaveByType.ToDictionary(x => x.LeaveType, x => x.Days)));
    }

    private async Task<List<Guid>?> ResolveEmployeeFilterAsync(AttendancePeriod period, GetPeriodSummaryListInput input)
    {
        var departmentIds = new List<Guid>(input.DepartmentIds);
        if (input.DepartmentId.HasValue) departmentIds.Add(input.DepartmentId.Value);
        var ids = await _scope.ResolveAsync(period, departmentIds, input.IncludeSubDepartments, input.AttendanceGroupId);

        if (!input.EmployeeId.HasValue) return ids;
        return ids == null ? new List<Guid> { input.EmployeeId.Value } : ids.Where(id => id == input.EmployeeId.Value).ToList();
    }

    private async Task FillWeComNoRecordAsync(AttendancePeriod period, Guid employeeId, List<EmployeePeriodDayDto> days)
    {
        var finder = LazyServiceProvider.LazyGetRequiredService<WeComNoRecordFinder>();
        var spans = (await finder.FindAsync(period, new[] { employeeId })).Pending;
        var rules = await finder.PreviousRulesAsync(spans);
        var marks = spans.SelectMany(s => s.Dates.Select(date => (Date: date, Span: s))).ToDictionary(x => x.Date, x => x.Span);
        var unwritten = (await LazyServiceProvider.LazyGetRequiredService<WeComUnwrittenPunchReader>().GetAsync(period, new[] { employeeId })).ToLookup(p => p.Date, p => p.TimeLocal);
        foreach (var day in days)
        {
            day.UnwrittenPunchTimesLocal = unwritten[day.Date].ToList();
            if (!marks.TryGetValue(day.Date, out var span)) continue;
            var rule = rules.GetValueOrDefault((employeeId, span.From));
            day.WeComNoRecord = new PeriodDayWeComNoRecordDto { From = span.From, To = span.To, Ongoing = span.Ongoing, PreviousRuleName = rule?.Name, PreviousRuleId = rule?.WeComRuleId };
        }
    }

    /// <summary>这个人本周期每天的「没排班有打卡」，与排班异常页、月报的天数同一判定；月报的天数待处理与已核对都算。</summary>
    private async Task<Dictionary<DateOnly, PeriodDayOffScheduleDto>> OffScheduleDaysAsync(AttendancePeriod period, Guid employeeId)
    {
        var dates = new List<DateOnly>();
        for (var d = period.DateFrom; d <= period.DateTo; d = d.AddDays(1)) dates.Add(d);
        var days = (await LazyServiceProvider.LazyGetRequiredService<UnscheduledPunchFinder>().FindAsync(dates, null, new[] { employeeId }, withDisplayNames: false))
            .Days.Where(d => d.NeedsCheck && d.EmployeeId == employeeId).ToList();
        var reviews = await LazyServiceProvider.LazyGetRequiredService<OffScheduleReviewPresenter>().CurrentAsync(days);
        return days.ToDictionary(d => d.Date, d => new PeriodDayOffScheduleDto
        {
            PunchTimesLocal = d.Unscheduled.ToList(), Review = reviews.GetValueOrDefault((d.EmployeeId, d.Date))
        });
    }
}
