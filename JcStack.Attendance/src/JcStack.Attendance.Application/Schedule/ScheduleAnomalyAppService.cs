using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Validation;

namespace JcStack.Attendance.Schedule;

/// <summary>某人某天的一条排班异常，按类型区分。两类的来源：没排班有打卡由 <see cref="UnscheduledPunchFinder"/> 判，班次与打卡不符取日结果的标志位。
/// <see cref="Review"/> 非空即已核对不改，不再算待处理。</summary>
public sealed record ScheduleAnomalyEntry(ScheduleAnomalyKind Kind, Guid EmployeeId, string EmployeeName, string? WeComAccount, string? Departments,
    Guid? AttendanceGroupId, string? GroupName, ScheduleAnomalyDayDto Day, OffScheduleReviewDto? Review = null);

/// <summary>工作台「排班异常」：本周期到今天，两类合在一起按人看；没排班有打卡另按日期看，可标为已核对不改。排班由前端调例外排班批量接口。</summary>
[Authorize(AttendancePermissions.Punches.Default)]
public class ScheduleAnomalyAppService : AttendanceAppService, IScheduleAnomalyAppService
{
    private readonly PeriodManager _periods;
    private readonly UnscheduledPunchFinder _unscheduled;
    private readonly IAttendanceDayRepository _days;
    private readonly EmployeePeriodDaysBuilder _builder;
    private readonly IRecalculationRunRepository _runs;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly PeriodEmployeeScope _scope;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ScheduleAnomalyExporter _exporter;
    private readonly OffScheduleReviewPresenter _reviews;
    private readonly OffScheduleReviewManager _reviewManager;
    private readonly IHolidayCalendarRepository _calendars;

    public ScheduleAnomalyAppService(PeriodManager periods, UnscheduledPunchFinder unscheduled, IAttendanceDayRepository days, EmployeePeriodDaysBuilder builder,
        IRecalculationRunRepository runs, IEmployeeRepository employees, IDepartmentRepository departments, IAttendanceGroupRepository groups,
        PeriodEmployeeScope scope, ITenantTimeZoneProvider tenantTimeZone, ScheduleAnomalyExporter exporter,
        OffScheduleReviewPresenter reviews, OffScheduleReviewManager reviewManager, IHolidayCalendarRepository calendars)
    {
        _periods = periods; _unscheduled = unscheduled; _days = days; _builder = builder; _runs = runs; _employees = employees;
        _departments = departments; _groups = groups; _scope = scope; _tenantTimeZone = tenantTimeZone; _exporter = exporter;
        _reviews = reviews; _reviewManager = reviewManager; _calendars = calendars;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<ScheduleAnomalySummaryDto> GetSummaryAsync(string code)
        => Summarize((await LoadAsync(code, null)).Entries);

    [DisableEntityChangeTracking]
    public virtual async Task<PagedResultDto<ScheduleAnomalyPersonDto>> GetPeopleAsync(string code, GetScheduleAnomalyPeopleInput input)
    {
        var (_, _, entries) = await LoadAsync(code, input.DepartmentId);
        var people = People(entries.Where(e => e.Kind == input.Kind && e.Review == null
            && (input.AttendanceGroupId == null || e.AttendanceGroupId == input.AttendanceGroupId)
            && Matches(e.EmployeeName, e.WeComAccount, input.Filter))).ToList();
        return new PagedResultDto<ScheduleAnomalyPersonDto>(people.Count, people.Skip(input.SkipCount).Take(input.MaxResultCount).ToList());
    }

    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportAsync(string code)
    {
        var (period, dates, entries) = await LoadAsync(code, null);
        var tz = await _tenantTimeZone.GetAsync();
        var stream = await _exporter.WriteAsync(Summarize(entries), entries.Where(e => e.Kind == ScheduleAnomalyKind.OffSchedule).ToList(),
            People(entries.Where(e => e.Kind == ScheduleAnomalyKind.ShiftMismatch)).ToList(), entries, dates, LocalTime.ToLocal(Clock.Now, tz));
        return new RemoteStreamContent(stream, $"schedule-anomalies-{period.Code}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    [DisableEntityChangeTracking]
    public virtual async Task<ListResultDto<OffScheduleDateDto>> GetOffScheduleDatesAsync(string code)
    {
        var (_, dates) = await PeriodDatesAsync(code);
        if (dates.Count == 0) return new ListResultDto<OffScheduleDateDto>(new List<OffScheduleDateDto>());
        var days = (await _unscheduled.FindAsync(dates, null)).Days.Where(d => d.NeedsCheck).ToList();
        var reviews = await _reviews.CurrentAsync(days);
        var holidays = await HolidayNamesAsync(days);
        return new ListResultDto<OffScheduleDateDto>(days.GroupBy(d => d.Date).OrderBy(g => g.Key).Select(g => new OffScheduleDateDto
        {
            Date = g.Key,
            Kinds = g.GroupBy(d => d.Schedule?.Kind).OrderBy(k => k.Key == null).ThenBy(k => k.Key)
                .Select(k => new OffScheduleKindCountDto { Kind = k.Key, People = k.Count() }).ToList(),
            HolidayName = HolidayLabel.Resolve(holidays.GetValueOrDefault(g.Key) ?? new List<string?>()),
            Reviewed = g.Count(d => reviews.ContainsKey((d.EmployeeId, d.Date))),
            Pending = g.Count(d => !reviews.ContainsKey((d.EmployeeId, d.Date)))
        }).ToList());
    }

    [DisableEntityChangeTracking]
    public virtual async Task<PagedResultDto<OffScheduleDayRowDto>> GetOffScheduleDayAsync(string code, GetOffScheduleDayInput input)
    {
        EnsureInPeriod(await _periods.GetRequiredAsync(code), input.Date, nameof(GetOffScheduleDayInput.Date));
        var days = (await _unscheduled.FindAsync(new[] { input.Date }, input.DepartmentId)).Days.Where(d => d.NeedsCheck).ToList();
        var reviews = await _reviews.CurrentAsync(days);
        var rows = days
            .Where(d => (input.AttendanceGroupId == null || d.Schedule?.AttendanceGroupId == input.AttendanceGroupId)
                        && Matches(d.EmployeeName ?? string.Empty, d.WeComAccount, input.Filter))
            .Select(d => new OffScheduleDayRowDto
            {
                EmployeeId = d.EmployeeId, EmployeeName = d.EmployeeName ?? string.Empty, WeComAccount = d.WeComAccount, Departments = d.Departments,
                AttendanceGroupId = d.Schedule?.AttendanceGroupId, AttendanceGroupName = d.GroupName, ScheduleKind = d.Schedule?.Kind,
                PunchTimesLocal = d.Unscheduled.ToList(), Review = reviews.GetValueOrDefault((d.EmployeeId, d.Date))
            })
            .Where(r => input.Status == null || (input.Status == OffScheduleStatus.Reviewed) == (r.Review != null))
            .OrderBy(r => r.Departments ?? string.Empty, StringComparer.Ordinal).ThenBy(r => r.WeComAccount ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(r => r.EmployeeId)
            .ToList();
        return new PagedResultDto<OffScheduleDayRowDto>(rows.Count, rows.Skip(input.SkipCount).Take(input.MaxResultCount).ToList());
    }

    /// <summary>记下的是此刻判出的没排上班的卡；条目已不在名单里（排上了班、卡被作废，或不在本周期）就跳过。</summary>
    [Authorize(AttendancePermissions.Schedules.Generate)]
    public virtual async Task<int> MarkOffScheduleReviewedAsync(string code, MarkOffScheduleReviewedInput input)
    {
        var period = await _periods.GetRequiredAsync(code);
        var items = input.Items.Where(i => period.DateFrom <= i.Date && i.Date <= period.DateTo).Select(i => (i.EmployeeId, i.Date)).Distinct().ToList();
        if (items.Count == 0) return 0;
        var report = await _unscheduled.FindAsync(items.Select(i => i.Date).Distinct().Order().ToList(), null);
        var offDays = report.Days.Where(d => d.NeedsCheck).ToDictionary(d => (d.EmployeeId, d.Date));
        var written = 0;
        foreach (var item in items)
        {
            if (!offDays.TryGetValue(item, out var day)) continue;
            await _reviewManager.MarkAsync(item.EmployeeId, item.Date, input.Reason!.Value, input.Note, day.Unscheduled);
            written++;
        }
        return written;
    }

    [Authorize(AttendancePermissions.Schedules.Generate)]
    public virtual async Task RevokeOffScheduleReviewAsync(string code, Guid employeeId, DateOnly date)
    {
        EnsureInPeriod(await _periods.GetRequiredAsync(code), date, nameof(date));
        await _reviewManager.RevokeAsync(employeeId, date);
    }

    private static void EnsureInPeriod(AttendancePeriod period, DateOnly date, string member)
    {
        if (date < period.DateFrom || date > period.DateTo)
            throw new AbpValidationException(new List<ValidationResult> { new($"日期 {date:yyyy-MM-dd} 不在周期 {period.Code} 内", new[] { member }) });
    }

    /// <summary>各人当天排班行所在考勤组用的日历里这一天的描述，按日期列出：组上指定了日历编码用那本，没指定用当年的默认日历，与生成排班同一口径。</summary>
    private async Task<Dictionary<DateOnly, List<string?>>> HolidayNamesAsync(IReadOnlyList<EmployeePunchDay> days)
    {
        var rows = days.Where(d => d.Schedule?.AttendanceGroupId != null).ToList();
        if (rows.Count == 0) return new Dictionary<DateOnly, List<string?>>();
        var groups = (await _groups.GetListByIdsAsync(rows.Select(d => d.Schedule!.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(g => g.Id);
        string? CodeOf(EmployeePunchDay d) => groups.GetValueOrDefault(d.Schedule!.AttendanceGroupId!.Value)?.AsOf(d.Date).HolidayCalendarCode;
        var codes = rows.Select(CodeOf).OfType<string>().Distinct().ToList();
        var calendars = new Dictionary<(int Year, string? Code), HolidayCalendar?>();
        foreach (var year in rows.Select(d => d.Date.Year).Distinct())
        {
            if (codes.Count > 0)
                foreach (var calendar in await _calendars.GetActiveListByCodesAsync(codes, year)) calendars[(year, calendar.Code)] = calendar;
            calendars[(year, null)] = await _calendars.FindDefaultAsync(year);
        }
        return rows.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Select(d =>
            groups.ContainsKey(d.Schedule!.AttendanceGroupId!.Value)
                ? calendars.GetValueOrDefault((d.Date.Year, CodeOf(d)))?.FindEntry(d.Date)?.Description
                : null).ToList());
    }

    private static bool Matches(string employeeName, string? weComAccount, string? filter)
        => string.IsNullOrWhiteSpace(filter)
           || employeeName.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)
           || (weComAccount?.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>一人一行，天数多的在前；组取最近一天的。</summary>
    public static IEnumerable<ScheduleAnomalyPersonDto> People(IEnumerable<ScheduleAnomalyEntry> entries)
        => entries.GroupBy(e => e.EmployeeId)
            .Select(g =>
            {
                var days = g.OrderBy(e => e.Day.Date).ToList();
                var last = days[^1];
                return new ScheduleAnomalyPersonDto
                {
                    EmployeeId = g.Key, EmployeeName = last.EmployeeName, WeComAccount = last.WeComAccount, Departments = last.Departments,
                    AttendanceGroupId = last.AttendanceGroupId, AttendanceGroupName = last.GroupName, Days = days.Select(e => e.Day).ToList()
                };
            })
            .OrderByDescending(p => p.Days.Count).ThenBy(p => p.EmployeeName, StringComparer.Ordinal);

    /// <summary>人数与按组汇总只算待处理：已核对不改的天另给人数。</summary>
    private static ScheduleAnomalySummaryDto Summarize(IReadOnlyList<ScheduleAnomalyEntry> entries)
    {
        int People(IEnumerable<ScheduleAnomalyEntry> e) => e.Select(x => x.EmployeeId).Distinct().Count();
        var pending = entries.Where(e => e.Review == null).ToList();
        var off = pending.Where(e => e.Kind == ScheduleAnomalyKind.OffSchedule).ToList();
        var mismatch = pending.Where(e => e.Kind == ScheduleAnomalyKind.ShiftMismatch).ToList();
        return new ScheduleAnomalySummaryDto
        {
            People = People(pending), OffSchedulePeople = People(off), ShiftMismatchPeople = People(mismatch),
            OffScheduleReviewedPeople = People(entries.Where(e => e.Review != null)),
            Groups = pending.GroupBy(e => (e.AttendanceGroupId, NoSchedule: e.Day.ScheduleKind == null))
                .Select(g => new ScheduleAnomalyGroupDto
                {
                    AttendanceGroupId = g.Key.AttendanceGroupId, GroupName = g.First().GroupName, NoSchedule = g.Key.NoSchedule,
                    OffSchedulePeople = People(g.Where(e => e.Kind == ScheduleAnomalyKind.OffSchedule)),
                    OffScheduleDays = g.Count(e => e.Kind == ScheduleAnomalyKind.OffSchedule),
                    ShiftMismatchPeople = People(g.Where(e => e.Kind == ScheduleAnomalyKind.ShiftMismatch)),
                    ShiftMismatchDays = g.Count(e => e.Kind == ScheduleAnomalyKind.ShiftMismatch),
                    People = People(g)
                })
                .OrderBy(g => g.NoSchedule).ThenByDescending(g => g.People).ThenBy(g => g.GroupName, StringComparer.Ordinal).ToList()
        };
    }

    /// <summary>本周期的第一天到今天（周期已过完则到最后一天）。</summary>
    private async Task<(AttendancePeriod Period, List<DateOnly> Dates)> PeriodDatesAsync(string code)
    {
        var period = await _periods.GetRequiredAsync(code);
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var to = period.DateTo < today ? period.DateTo : today;
        var dates = new List<DateOnly>();
        for (var d = period.DateFrom; d <= to; d = d.AddDays(1)) dates.Add(d);
        return (period, dates);
    }

    private async Task<(AttendancePeriod Period, List<DateOnly> Dates, List<ScheduleAnomalyEntry> Entries)> LoadAsync(string code, Guid? departmentId)
    {
        var (period, dates) = await PeriodDatesAsync(code);
        if (dates.Count == 0) return (period, dates, new List<ScheduleAnomalyEntry>());
        var to = dates[^1];

        var entries = new List<ScheduleAnomalyEntry>();
        var offDays = (await _unscheduled.FindAsync(dates, departmentId)).Days.Where(d => d.NeedsCheck).ToList();
        var reviews = await _reviews.CurrentAsync(offDays);
        entries.AddRange(offDays.Select(d => new ScheduleAnomalyEntry(ScheduleAnomalyKind.OffSchedule, d.EmployeeId, d.EmployeeName ?? string.Empty,
            d.WeComAccount, d.Departments, d.Schedule?.AttendanceGroupId, d.GroupName,
            new ScheduleAnomalyDayDto { Date = d.Date, ScheduleKind = d.Schedule?.Kind, ShiftName = d.ShiftName, PunchTimesLocal = d.Unscheduled.ToList() },
            reviews.GetValueOrDefault((d.EmployeeId, d.Date)))));

        var scope = departmentId is { } id ? await _scope.ResolveAsync(period, new[] { id }, true, null) : null;
        var mismatches = await _days.GetShiftMismatchDaysAsync(period.DateFrom, to, scope);
        if (mismatches.Count > 0) entries.AddRange(await MismatchEntriesAsync(period, mismatches));
        return (period, dates, entries);
    }

    private async Task<List<ScheduleAnomalyEntry>> MismatchEntriesAsync(AttendancePeriod period, List<(Guid EmployeeId, DateOnly Date)> mismatches)
    {
        var ids = mismatches.Select(m => m.EmployeeId).Distinct().ToList();
        var built = await _builder.BuildManyAsync(ids, period, await _runs.GetLatestOverlappingAsync(period.DateFrom, period.DateTo), includePunches: true);
        var groupOf = (await _days.GetListByEmployeesAsync(ids, period.DateFrom, period.DateTo)).ToDictionary(d => (d.EmployeeId, d.Date), d => d.AttendanceGroupId);
        var groups = (await _groups.GetListAsync()).ToDictionary(g => g.Id);
        var employees = (await _employees.GetListByIdsAsync(ids, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);

        var entries = new List<ScheduleAnomalyEntry>();
        foreach (var (employeeId, date) in mismatches)
        {
            var day = built.GetValueOrDefault(employeeId)?.FirstOrDefault(d => d.Date == date);
            if (day == null || !employees.TryGetValue(employeeId, out var employee)) continue;
            var groupId = groupOf.GetValueOrDefault((employeeId, date));
            entries.Add(new ScheduleAnomalyEntry(ScheduleAnomalyKind.ShiftMismatch, employeeId, employee.Name, employee.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentPathText.Join(employee, departments), groupId, groupId is { } g ? groups.GetValueOrDefault(g)?.AsOf(date).Name : null,
                new ScheduleAnomalyDayDto
                {
                    Date = date, ScheduleKind = day.Kind, ShiftName = day.ShiftName,
                    PunchTimesLocal = day.Punches.Where(p => !p.Voided && !p.Superseded).Select(p => p.AtLocal).ToList(),
                    Verdict = MismatchVerdict(day)
                }));
        }
        return entries;
    }

    /// <summary>「08:07 下班卡当上班卡；按排班原算 迟到 7 分钟」：与网页抽屉同一口径，取被挑中的卡与卡自带的上下班。</summary>
    public static string MismatchVerdict(EmployeePeriodDayDto day)
    {
        var sides = day.Punches.Where(p => !p.Voided && !p.Superseded && p.Side != null)
            .GroupBy(p => p.AtLocal).ToDictionary(g => g.Key, g => g.First().Side!.Value);
        var parts = new List<string>();
        foreach (var segment in day.Segments.OrderBy(s => s.Index))
        {
            if (segment.CheckInLocal is { } checkIn && sides.TryGetValue(checkIn, out var inSide) && inSide == PunchType.CheckOut)
                parts.Add($"{checkIn:HH:mm} 下班卡当上班卡");
            if (segment.CheckOutLocal is { } checkOut && sides.TryGetValue(checkOut, out var outSide) && outSide == PunchType.CheckIn)
                parts.Add($"{checkOut:HH:mm} 上班卡当下班卡");
        }
        if (day.RawFigures is { } raw)
            parts.Add("按排班原算 " + ConfirmPayload.Describe(raw.IssueFlags & ~AttendanceIssueFlags.ShiftMismatch, raw.LateMinutes, raw.EarlyLeaveMinutes, raw.AbsentMinutes));
        return string.Join("；", parts);
    }
}
