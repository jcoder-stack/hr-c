using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Correction.BulkMakeup;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Content;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Correction;

/// <summary>批量补卡：导出缺卡的日子，HR 填好时间后预览、导入成补卡纠正；判定都交给领域，这里只取数与组装。</summary>
public class BulkMakeupAppService : AttendanceAppService, IBulkMakeupAppService
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private readonly PeriodManager _periods;
    private readonly BulkMakeupFinder _finder;
    private readonly BulkMakeupWorkbookReader _reader;
    private readonly CorrectionManager _manager;
    private readonly WeComUnwrittenPunchReader _unwritten;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IShiftRepository _shifts;
    private readonly IPunchRecordRepository _punches;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public BulkMakeupAppService(PeriodManager periods, BulkMakeupFinder finder, BulkMakeupWorkbookReader reader, CorrectionManager manager, WeComUnwrittenPunchReader unwritten,
        IEmployeeRepository employees, IDepartmentRepository departments, IAttendanceGroupRepository groups, IShiftRepository shifts, IPunchRecordRepository punches,
        ITenantTimeZoneProvider tenantTimeZone)
    {
        _periods = periods; _finder = finder; _reader = reader; _manager = manager; _unwritten = unwritten;
        _employees = employees; _departments = departments; _groups = groups; _shifts = shifts; _punches = punches; _tenantTimeZone = tenantTimeZone;
    }

    [Authorize(AttendancePermissions.Calculation.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<BulkMakeupSummaryDto> GetSummaryAsync(string code)
    {
        var (days, accounts) = await FindAsync(await _periods.GetRequiredAsync(code));
        var exportable = days.Where(d => accounts.ContainsKey(d.EmployeeId)).ToList();
        return new BulkMakeupSummaryDto
        {
            Categories = Enum.GetValues<BulkMakeupCategory>().Select(c => new BulkMakeupCategoryCountDto
            {
                Category = c,
                People = exportable.Where(d => d.Category == c).Select(d => d.EmployeeId).Distinct().Count(),
                Days = exportable.Count(d => d.Category == c)
            }).ToList(),
            NoAccountPeople = days.Where(d => !accounts.ContainsKey(d.EmployeeId)).Select(d => d.EmployeeId).Distinct().Count()
        };
    }

    [Authorize(AttendancePermissions.Calculation.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportAsync(string code, BulkMakeupExportInput input)
    {
        var period = await _periods.GetRequiredAsync(code);
        var (all, accounts) = await FindAsync(period);
        var categories = input.Categories is { Count: > 0 } c ? c.ToHashSet() : null;
        var groupIds = input.AttendanceGroupIds is { Count: > 0 } g ? g.ToHashSet() : null;
        var days = all.Where(d => accounts.ContainsKey(d.EmployeeId)
                                  && (categories == null || categories.Contains(d.Category))
                                  && (groupIds == null || (d.AttendanceGroupId is { } id && groupIds.Contains(id))))
            .OrderBy(d => d.Date).ThenBy(d => accounts[d.EmployeeId], StringComparer.Ordinal).ToList();

        var ids = days.Select(d => d.EmployeeId).ToHashSet();
        var employees = (await _employees.GetListByIdsAsync(ids, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var groups = (await _groups.GetListByIdsAsync(days.Where(d => d.AttendanceGroupId.HasValue).Select(d => d.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(x => x.Id);
        var shifts = (await _shifts.GetListByIdsAsync(days.Where(d => d.ShiftId.HasValue).Select(d => d.ShiftId!.Value).Distinct().ToList())).ToDictionary(x => x.Id);
        var unwritten = days.Any(d => d.Category == BulkMakeupCategory.WeComNoRecord)
            ? (await _unwritten.GetAsync(period, days.Where(d => d.Category == BulkMakeupCategory.WeComNoRecord).Select(d => d.EmployeeId).ToHashSet())).ToLookup(p => (p.EmployeeId, p.Date))
            : Enumerable.Empty<WeComUnwrittenPunchTime>().ToLookup(p => (p.EmployeeId, p.Date));
        var segments = Math.Max(1, days.Select(d => d.SegmentCount).DefaultIfEmpty(0).Max());
        var (requests, pending) = days.Count == 0
            ? (new Dictionary<(Guid EmployeeId, DateOnly Date), string>(), new Dictionary<(Guid EmployeeId, DateOnly Date), string>())
            : (await LazyServiceProvider.LazyGetRequiredService<AppliedRequestTexts>().LoadAsync(ids, days.Min(d => d.Date), days.Max(d => d.Date)),
                await LazyServiceProvider.LazyGetRequiredService<PendingRequestKinds>().LoadAsync(ids.ToList(), days.Min(d => d.Date), days.Max(d => d.Date)));

        var rows = days.Select(day =>
        {
            var employee = employees.GetValueOrDefault(day.EmployeeId);
            var shiftName = day.ShiftId is { } shiftId ? shifts.GetValueOrDefault(shiftId)?.AsOf(day.Date).Name : null;
            var times = string.Join(" / ", Enumerable.Range(1, day.SegmentCount).Select(s =>
                $"{BulkMakeupSheet.TimeText(day.Find(s, PunchType.CheckIn)!.ExpectedLocal, day.Date)}-{BulkMakeupSheet.TimeText(day.Find(s, PunchType.CheckOut)!.ExpectedLocal, day.Date)}"));
            var weCom = unwritten[(day.EmployeeId, day.Date)].ToList();
            var (count, remark) = BulkMakeupSheet.Prefill(day.Category);
            return new BulkMakeupWorkbook.Row(new[]
                {
                    accounts[day.EmployeeId], employee?.Name ?? string.Empty, employee != null ? DepartmentPathText.Join(employee, departments) ?? string.Empty : string.Empty,
                    day.AttendanceGroupId is { } groupId ? groups.GetValueOrDefault(groupId)?.AsOf(day.Date).Name ?? string.Empty : string.Empty,
                    day.Date.ToString(BulkMakeupSheet.DateFormat), BulkMakeupSheet.WeekdayName(day.Date),
                    shiftName == null ? times : $"{shiftName} {times}",
                    BulkMakeupSheet.CategoryName(day.Category), BulkMakeupSheet.MissingText(day),
                    day.Category == BulkMakeupCategory.WeComNoRecord && weCom.Count > 0
                        ? string.Join("、", weCom.Select(p => BulkMakeupSheet.TimeText(p.TimeLocal, day.Date)))
                        : BulkMakeupSheet.Nothing,
                    requests.GetValueOrDefault((day.EmployeeId, day.Date)) ?? BulkMakeupSheet.Nothing,
                    pending.GetValueOrDefault((day.EmployeeId, day.Date)) ?? BulkMakeupSheet.Nothing
                },
                Enumerable.Range(1, segments).SelectMany(s => new[] { PunchType.CheckIn, PunchType.CheckOut }.Select(side => Cell(day.Find(s, side), day.Date))).ToList(),
                count, remark);
        }).ToList();

        return new RemoteStreamContent(BulkMakeupWorkbook.Write(rows, segments), $"bulk-makeup-{period.Code}.xlsx", XlsxContentType);
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    [DisableEntityChangeTracking]
    public virtual async Task<BulkMakeupPreviewDto> PreviewAsync(string code, BulkMakeupFileInput input) => ToPreview(await PlanFileAsync(code, input));

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<BulkMakeupImportResultDto> ImportAsync(string code, BulkMakeupFileInput input) => await ImportAsync(await PlanFileAsync(code, input));

    [Authorize(AttendancePermissions.Corrections.Create)]
    [DisableEntityChangeTracking]
    public virtual async Task<BulkMakeupPreviewDto> PreviewEntriesAsync(string code, BulkMakeupEntriesInput input) => ToPreview(await PlanEntriesAsync(code, input));

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<BulkMakeupImportResultDto> ImportEntriesAsync(string code, BulkMakeupEntriesInput input) => await ImportAsync(await PlanEntriesAsync(code, input));

    private static BulkMakeupPreviewDto ToPreview(BulkMakeupPlan plan) => new()
    {
        Cards = plan.Cards.Count,
        People = plan.Cards.Select(c => c.EmployeeId).Distinct().Count(),
        Days = plan.Cards.Select(c => (c.EmployeeId, c.Date)).Distinct().Count(),
        Skipped = plan.Skipped.Select(s => new BulkMakeupSkipDto { Row = s.Row, WeComAccount = s.Account, Date = s.Date, Column = s.Column, Reason = s.Reason }).ToList(),
        Errors = plan.Errors.Select(e => new BulkMakeupErrorDto { Row = e.Row, WeComAccount = e.Account, Date = e.Date, Column = e.Column, Kind = e.Kind, Message = e.Message }).ToList()
    };

    private async Task<BulkMakeupImportResultDto> ImportAsync(BulkMakeupPlan plan)
    {
        if (plan.Errors.Count > 0) throw new BusinessException(AttendanceErrorCodes.BulkMakeupHasErrors).WithData("Count", plan.Errors.Count);
        if (plan.Cards.Count == 0) return new BulkMakeupImportResultDto();

        // 纠正的日期跟打卡时刻走，与手工补卡一样：次日的卡记在次日，核算按归属窗口归回前一天的班
        var drafts = plan.Cards.Select(c => new CorrectionDraft(c.EmployeeId, DateOnly.FromDateTime(c.Local), DateOnly.FromDateTime(c.Local),
            new AddPunchPayload(c.Utc, PunchKind.Normal, c.CountAsMakeup, c.Side), c.Reason)).ToList();
        await _manager.CreatePunchesAsync(drafts);
        return new BulkMakeupImportResultDto
        {
            Cards = plan.Cards.Count,
            People = plan.Cards.Select(c => c.EmployeeId).Distinct().Count(),
            Days = plan.Cards.Select(c => (c.EmployeeId, c.Date)).Distinct().Count()
        };
    }

    private static (BulkMakeupWorkbook.CardCell, string) Cell(MakeupCard? card, DateOnly date) => card?.State switch
    {
        MakeupCardState.Missing => (BulkMakeupWorkbook.CardCell.Missing, string.Empty),
        MakeupCardState.Punched => (BulkMakeupWorkbook.CardCell.Punched, BulkMakeupSheet.PunchedText(card.PunchedLocal!.Value, date)),
        _ => (BulkMakeupWorkbook.CardCell.NotNeeded, BulkMakeupSheet.NotNeeded)
    };

    /// <summary>判定出的缺卡日，以及其中有企微账号的人的账号。</summary>
    private async Task<(List<MissingCardDay> Days, Dictionary<Guid, string> Accounts)> FindAsync(AttendancePeriod period)
    {
        var days = await _finder.FindAsync(period);
        var accounts = (await _employees.GetListByIdsAsync(days.Select(d => d.EmployeeId).ToHashSet(), includeDetails: true))
            .Select(e => (e.Id, Account: e.FindExternalId(ExternalIdProvider.WeCom)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Account))
            .ToDictionary(x => x.Id, x => x.Account!);
        return (days, accounts);
    }

    private async Task<BulkMakeupPlan> PlanFileAsync(string code, BulkMakeupFileInput input)
    {
        var period = await _periods.GetRequiredAsync(code);
        var bytes = await ImportUploadReader.ReadAsync(input.File, AttendanceConsts.MaxImportFileBytes)
                    ?? throw new BusinessException(AttendanceErrorCodes.ImportFileTooLarge);
        var rows = _reader.Read(new MemoryStream(bytes));
        return await PlanAsync(period, rows.Select(r => r.Account), (_, _) => (rows, new List<BulkMakeupError>()));
    }

    private async Task<BulkMakeupPlan> PlanEntriesAsync(string code, BulkMakeupEntriesInput input)
    {
        var period = await _periods.GetRequiredAsync(code);
        var entries = input.Entries.Select(e => new BulkMakeupEntry((e.WeComAccount ?? string.Empty).Trim(), e.Date,
            (e.Cards ?? new()).Select(c => new BulkMakeupEntryCard(c.Segment, c.Side, c.Time ?? string.Empty)).ToList(), e.CountAsMakeup, e.Remark ?? string.Empty)).ToList();
        return await PlanAsync(period, entries.Select(e => e.Account), (accounts, listed) => BulkMakeupEntries.ToRows(entries, accounts, listed));
    }

    private async Task<BulkMakeupPlan> PlanAsync(AttendancePeriod period, IEnumerable<string> rowAccounts,
        Func<IReadOnlyDictionary<string, Guid>, IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), MissingCardDay>, (List<BulkMakeupRow> Rows, List<BulkMakeupError> Errors)> build)
    {
        var fileAccounts = rowAccounts.Where(a => a.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var accounts = (await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, fileAccounts))
            .Select(e => (Account: e.FindExternalId(ExternalIdProvider.WeCom), e.Id))
            .Where(x => x.Account != null)
            .GroupBy(x => x.Account!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        var listed = (await _finder.FindAsync(period)).ToDictionary(d => (d.EmployeeId, d.Date));

        var zone = await _tenantTimeZone.GetAsync();
        var existing = accounts.Count == 0
            ? new Dictionary<Guid, HashSet<DateTime>>()
            : await _punches.GetExistingMinutesAsync(accounts.Values.ToHashSet(),
                LocalTime.ToUtc(period.DateFrom, TimeSpan.Zero, zone), LocalTime.ToUtc(period.DateTo.AddDays(2), TimeSpan.Zero, zone));

        var (rows, entryErrors) = build(accounts, listed);
        var plan = BulkMakeupImport.Validate(rows, new BulkMakeupContext(period.Code, period.DateFrom, period.DateTo, period.IsClosed, accounts, listed, existing, zone));
        return entryErrors.Count == 0 ? plan : plan with { Errors = entryErrors.Concat(plan.Errors).OrderBy(e => e.Row ?? 0).ToList() };
    }
}
