using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction.BulkExcuse;
using JcStack.Attendance.Correction.BulkMakeup;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Content;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Correction;

/// <summary>批量豁免旷工：导出旷工的日子，HR 核对后填确认与备注，预览、导入成豁免判定纠正；判定都交给领域，这里只取数与组装。</summary>
public class BulkExcuseAppService : AttendanceAppService, IBulkExcuseAppService
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>批量豁免只豁免旷工；缺卡随之不判由核算负责。</summary>
    private const AttendanceIssueFlags ExcusedFlags = AttendanceIssueFlags.Absent;

    private readonly PeriodManager _periods;
    private readonly BulkExcuseFinder _finder;
    private readonly BulkExcuseWorkbookReader _reader;
    private readonly CorrectionManager _manager;
    private readonly AttendanceDayManager _dayManager;
    private readonly WeComNoRecordFinder _weComNoRecord;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IShiftRepository _shifts;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IPunchRecordRepository _punches;
    private readonly ICorrectionRepository _corrections;
    private readonly AppliedRequestTexts _requestTexts;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public BulkExcuseAppService(PeriodManager periods, BulkExcuseFinder finder, BulkExcuseWorkbookReader reader, CorrectionManager manager, AttendanceDayManager dayManager,
        WeComNoRecordFinder weComNoRecord, IEmployeeRepository employees, IDepartmentRepository departments, IAttendanceGroupRepository groups, IShiftRepository shifts,
        IAttendanceDayRepository days, IEmployeeDayScheduleRepository schedules, IPunchRecordRepository punches, ICorrectionRepository corrections,
        AppliedRequestTexts requestTexts, ITenantTimeZoneProvider tenantTimeZone)
    {
        _periods = periods; _finder = finder; _reader = reader; _manager = manager; _dayManager = dayManager; _weComNoRecord = weComNoRecord;
        _employees = employees; _departments = departments; _groups = groups; _shifts = shifts; _days = days; _schedules = schedules; _punches = punches;
        _corrections = corrections; _requestTexts = requestTexts; _tenantTimeZone = tenantTimeZone;
    }

    [Authorize(AttendancePermissions.Calculation.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<BulkExcuseSummaryDto> GetSummaryAsync(string code)
    {
        var (finding, accounts) = await FindAsync(await _periods.GetRequiredAsync(code));
        var exportable = finding.Listed.Where(d => accounts.ContainsKey(d.EmployeeId)).ToList();
        var noAccount = finding.Listed.Where(d => !accounts.ContainsKey(d.EmployeeId)).ToList();
        return new BulkExcuseSummaryDto
        {
            People = exportable.Select(d => d.EmployeeId).Distinct().Count(),
            Days = exportable.Count,
            NoAccountPeople = noAccount.Select(d => d.EmployeeId).Distinct().Count(),
            NoAccountDays = noAccount.Count,
            ConcludedDays = finding.ConcludedAbsent.Count,
            TodayDays = finding.Today.Count
        };
    }

    [Authorize(AttendancePermissions.Calculation.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportAsync(string code, BulkExcuseExportInput input)
    {
        var period = await _periods.GetRequiredAsync(code);
        var (finding, accounts) = await FindAsync(period);
        var groupIds = input.AttendanceGroupIds is { Count: > 0 } g ? g.ToHashSet() : null;
        bool InGroups(AbsentDaySource d) => groupIds == null || (d.AttendanceGroupId is { } id && groupIds.Contains(id));
        var listed = finding.Listed.Where(d => accounts.ContainsKey(d.EmployeeId) && InGroups(d))
            .OrderBy(d => d.Date).ThenBy(d => accounts[d.EmployeeId], StringComparer.Ordinal).ToList();
        var noAccount = finding.Listed.Where(d => !accounts.ContainsKey(d.EmployeeId) && InGroups(d)).ToList();
        var gap = BulkExcuseSheet.GapNote(listed.Count, finding.ConcludedAbsent.Count(InGroups), finding.Today.Count(InGroups),
            noAccount.Select(d => d.EmployeeId).Distinct().Count(), noAccount.Count);

        var rows = new List<BulkExcuseWorkbook.Row>();
        if (listed.Count > 0)
        {
            var details = await LoadDetailsAsync(period, listed);
            rows.AddRange(listed.Select(day => new BulkExcuseWorkbook.Row(details.Describe(day, accounts[day.EmployeeId]))));
        }
        return new RemoteStreamContent(BulkExcuseWorkbook.Write(rows, gap), $"bulk-excuse-{period.Code}.xlsx", XlsxContentType);
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    [DisableEntityChangeTracking]
    public virtual async Task<BulkExcusePreviewDto> PreviewAsync(string code, BulkExcuseFileInput input)
    {
        var plan = await PlanAsync(code, input);
        return new BulkExcusePreviewDto
        {
            Days = plan.Days.Count,
            People = plan.Days.Select(d => d.EmployeeId).Distinct().Count(),
            Skipped = plan.Skipped.Select(s => new BulkExcuseSkipDto { Row = s.Row, WeComAccount = s.Account, Date = s.Date, Reason = s.Reason }).ToList(),
            Errors = plan.Errors.Select(e => new BulkExcuseErrorDto { Row = e.Row, WeComAccount = e.Account, Date = e.Date, Column = e.Column, Kind = e.Kind, Message = e.Message }).ToList()
        };
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<BulkExcuseImportResultDto> ImportAsync(string code, BulkExcuseFileInput input)
    {
        var plan = await PlanAsync(code, input);
        if (plan.Errors.Count > 0) throw new BusinessException(AttendanceErrorCodes.BulkExcuseHasErrors).WithData("Count", plan.Errors.Count);
        if (plan.Days.Count == 0) return new BulkExcuseImportResultDto();

        await _manager.CreateExcusalsAsync(plan.Days.Select(d => new CorrectionDraft(d.EmployeeId, d.Date, d.Date, new ExcuseDayPayload(ExcusedFlags), d.Reason)).ToList());
        return new BulkExcuseImportResultDto { Days = plan.Days.Count, People = plan.Days.Select(d => d.EmployeeId).Distinct().Count() };
    }

    /// <summary>判定出的旷工日，以及其中有企微账号的人的账号。</summary>
    private async Task<(AbsentDayFinding Finding, Dictionary<Guid, string> Accounts)> FindAsync(AttendancePeriod period)
    {
        var finding = await _finder.FindAsync(period);
        var accounts = (await _employees.GetListByIdsAsync(finding.Listed.Select(d => d.EmployeeId).ToHashSet(), includeDetails: true))
            .Select(e => (e.Id, Account: e.FindExternalId(ExternalIdProvider.WeCom)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Account))
            .ToDictionary(x => x.Id, x => x.Account!);
        return (finding, accounts);
    }

    private async Task<BulkExcusePlan> PlanAsync(string code, BulkExcuseFileInput input)
    {
        var period = await _periods.GetRequiredAsync(code);
        var bytes = await ImportUploadReader.ReadAsync(input.File, AttendanceConsts.MaxImportFileBytes)
                    ?? throw new BusinessException(AttendanceErrorCodes.ImportFileTooLarge);
        var rows = _reader.Read(new MemoryStream(bytes));
        var fileAccounts = rows.Select(r => r.Account).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var accounts = (await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, fileAccounts))
            .Select(e => (Account: e.FindExternalId(ExternalIdProvider.WeCom), e.Id))
            .Where(x => x.Account != null)
            .GroupBy(x => x.Account!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        return BulkExcuseImport.Validate(rows, new BulkExcuseContext(period.Code, period.DateFrom, period.DateTo, period.IsClosed, accounts, await _finder.FindAsync(period)));
    }

    /// <summary>导出这些天要核对的全部内容；「豁免后工时」由核算干跑给出，与提交后的重算同一条路。</summary>
    private async Task<ExportDetails> LoadDetailsAsync(AttendancePeriod period, IReadOnlyList<AbsentDaySource> listed)
    {
        var ids = listed.Select(d => d.EmployeeId).ToHashSet();
        var from = listed.Min(d => d.Date);
        var to = listed.Max(d => d.Date);
        var zone = await _tenantTimeZone.GetAsync();

        var schedules = (await _schedules.GetListByEmployeesAsync(ids, from, to)).ToDictionary(s => (s.EmployeeId, s.Date));
        var windows = listed.Select(d => schedules.GetValueOrDefault((d.EmployeeId, d.Date))).Where(s => s != null).ToList();
        var voided = (await _corrections.GetListInRangeAsync(from.AddDays(-1), to.AddDays(1), activeOnly: true))
            .Where(c => c.Kind == CorrectionKind.VoidPunch).Select(c => ((VoidPunchPayload)c.ReadPayload()).PunchId).ToHashSet();
        var punches = windows.Count == 0
            ? new List<PunchRecord>()
            : (await _punches.GetListByEmployeesAsync(ids, windows.Min(s => s!.WindowStartUtc), windows.Max(s => s!.WindowEndUtc))).Where(p => !voided.Contains(p.Id)).ToList();

        var days = (await _days.GetListByEmployeesAsync(ids, from, to)).ToDictionary(d => (d.EmployeeId, d.Date));
        var requests = await _requestTexts.DescribeAsync(days.Values);

        var after = new Dictionary<(Guid, DateOnly), DayFigures>();
        foreach (var person in listed.GroupBy(d => d.EmployeeId))
            foreach (var (date, figures) in await _dayManager.PreviewExcusalsAsync(person.Key, person.Select(d => d.Date).ToHashSet(), ExcusedFlags))
                after[(person.Key, date)] = figures;

        var weCom = (await _weComNoRecord.FindAsync(period, ids)).PendingDays.Select(d => (d.EmployeeId, d.Date)).ToHashSet();
        var employees = (await _employees.GetListByIdsAsync(ids, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var groups = (await _groups.GetListByIdsAsync(listed.Where(d => d.AttendanceGroupId.HasValue).Select(d => d.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(x => x.Id);
        var shifts = (await _shifts.GetListByIdsAsync(listed.Where(d => d.ShiftId.HasValue).Select(d => d.ShiftId!.Value).Distinct().ToList())).ToDictionary(x => x.Id);

        var pending = await LazyServiceProvider.LazyGetRequiredService<PendingRequestKinds>().LoadAsync(ids.ToList(), from, to);
        return new ExportDetails(zone, schedules, punches.ToLookup(p => p.EmployeeId), days, requests, after, weCom, employees, departments, groups, shifts, pending);
    }

    private sealed record ExportDetails(
        TimeZoneInfo Zone,
        Dictionary<(Guid, DateOnly), EmployeeDaySchedule> Schedules,
        ILookup<Guid, PunchRecord> Punches,
        Dictionary<(Guid, DateOnly), AttendanceDay> Days,
        Dictionary<(Guid EmployeeId, DateOnly Date), string> Requests,
        Dictionary<(Guid, DateOnly), DayFigures> After,
        HashSet<(Guid, DateOnly)> WeComNoRecord,
        Dictionary<Guid, Employee> Employees,
        Dictionary<Guid, Department> Departments,
        Dictionary<Guid, AttendanceGroup> Groups,
        Dictionary<Guid, Shift> Shifts,
        Dictionary<(Guid EmployeeId, DateOnly Date), string> Pending)
    {
        /// <summary>按 <see cref="BulkExcuseSheet.SystemColumns"/> 的列序写出一天。</summary>
        public IReadOnlyList<string> Describe(AbsentDaySource source, string account)
        {
            var key = (source.EmployeeId, source.Date);
            var employee = Employees.GetValueOrDefault(source.EmployeeId);
            var day = Days.GetValueOrDefault(key);
            return new[]
            {
                account,
                employee?.Name ?? string.Empty,
                employee != null ? DepartmentPathText.Join(employee, Departments) ?? string.Empty : string.Empty,
                source.AttendanceGroupId is { } groupId ? Groups.GetValueOrDefault(groupId)?.AsOf(source.Date).Name ?? string.Empty : string.Empty,
                source.Date.ToString(BulkMakeupSheet.DateFormat),
                BulkMakeupSheet.WeekdayName(source.Date),
                ShiftText(source, day),
                BulkExcuseSheet.DurationText(source.Figures.AbsentMinutes),
                BulkExcuseSheet.OtherIssuesText(source.Figures, WeComNoRecord.Contains(key)),
                PunchText(source),
                Requests.GetValueOrDefault(key) ?? BulkExcuseSheet.Nothing,
                Pending.GetValueOrDefault(key) ?? BulkExcuseSheet.Nothing,
                BulkExcuseSheet.DurationText(source.Figures.TotalWorkMinutes),
                After.TryGetValue(key, out var after) ? BulkExcuseSheet.DurationText(after.TotalWorkMinutes) : string.Empty
            };
        }

        private string ShiftText(AbsentDaySource source, AttendanceDay? day)
        {
            var name = source.ShiftId is { } shiftId ? Shifts.GetValueOrDefault(shiftId)?.AsOf(source.Date).Name : null;
            var times = day == null ? string.Empty : string.Join(" / ", day.Segments.OrderBy(s => s.Index).Select(s =>
                $"{BulkMakeupSheet.TimeText(Local(s.PlannedStartUtc), source.Date)}-{BulkMakeupSheet.TimeText(Local(s.PlannedEndUtc), source.Date)}"));
            return string.Join(" ", new[] { name, times }.Where(x => !string.IsNullOrEmpty(x)));
        }

        /// <summary>这天归属窗口里的卡（不含被作废的）。</summary>
        private string PunchText(AbsentDaySource source)
        {
            if (Schedules.GetValueOrDefault((source.EmployeeId, source.Date)) is not { } schedule) return BulkExcuseSheet.NoPunch;
            var times = Punches[source.EmployeeId].Where(p => p.PunchTimeUtc >= schedule.WindowStartUtc && p.PunchTimeUtc < schedule.WindowEndUtc)
                .OrderBy(p => p.PunchTimeUtc).Select(p => BulkMakeupSheet.TimeText(Local(p.PunchTimeUtc), source.Date)).ToList();
            return times.Count == 0 ? BulkExcuseSheet.NoPunch : string.Join("、", times);
        }

        private DateTime Local(DateTime utc) => LocalTime.ToLocal(utc, Zone);
    }
}
