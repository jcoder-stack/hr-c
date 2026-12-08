using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class FrontlineReconcileAppService : AttendanceAppService, IFrontlineReconcileAppService
{
    private readonly PeriodManager _manager;
    private readonly IEmployeeRepository _employees;
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionManager _correctionManager;
    private readonly PeriodFreshnessChecker _freshness;
    private readonly ReconcileSnapshotStore _store;
    private readonly FrontlineSystemDays _systemDays;
    private readonly FrontlineDayEvidence _evidence;

    public FrontlineReconcileAppService(PeriodManager manager, IEmployeeRepository employees, ICorrectionRepository corrections, CorrectionManager correctionManager,
        PeriodFreshnessChecker freshness, ReconcileSnapshotStore store, FrontlineSystemDays systemDays, FrontlineDayEvidence evidence)
    {
        _manager = manager; _employees = employees; _corrections = corrections; _correctionManager = correctionManager; _freshness = freshness; _store = store; _systemDays = systemDays;
        _evidence = evidence;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<FrontlineReconcileResultDto> GetAsync(string code, FrontlineCompareItems items = FrontlineCompareItems.Default)
    {
        var period = await _manager.GetRequiredAsync(code);
        var files = await _store.GetFrontlineFilesAsync(period.Code);
        if (files.Count == 0) return new FrontlineReconcileResultDto { PeriodCode = period.Code, CompareItems = items };
        return await CompareAsync(period, files, items, withEvidence: true);
    }

    [DisableEntityChangeTracking]
    public virtual async Task<FrontlineReconcileCountsDto> GetCountsAsync(string code, FrontlineCompareItems items = FrontlineCompareItems.Default)
    {
        var period = await _manager.GetRequiredAsync(code);
        var files = await _store.GetFrontlineFilesAsync(period.Code);
        var result = files.Count == 0 ? new FrontlineReconcileResultDto() : await CompareAsync(period, files, items, withEvidence: false);
        return new FrontlineReconcileCountsDto { Imported = result.Files.Count > 0, DifferPeople = result.DifferPeople, PendingDays = result.People.Sum(p => p.PendingDays) };
    }

    private async Task<FrontlineReconcileResultDto> CompareAsync(AttendancePeriod period, List<FrontlineSheetFile> files, FrontlineCompareItems items, bool withEvidence)
    {
        var userNames = await _store.UserNamesAsync(files.Select(f => f.SavedBy));
        var month = new DateOnly(period.DateFrom.Year, period.DateFrom.Month, 1);
        var keepSystemLeaveType = KeepSystemLeaveType(items);
        var result = new FrontlineReconcileResultDto
        {
            PeriodCode = period.Code, CompareItems = items, SummarizedAtUtc = period.SummarizedAtUtc, SummaryOutdated = await _freshness.IsSummaryOutdatedAsync(period),
            Files = files.Select(f => new FrontlineFileDto
            {
                FileName = f.FileName, ImportBatchId = f.ImportBatchId, SavedAtUtc = f.SavedAtUtc, SavedByName = f.SavedBy is { } by ? userNames.GetValueOrDefault(by) : null
            }).ToList()
        };
        var superseded = FrontlineSheetFiles.Resolve(files, month).Superseded.GroupBy(x => (x.FileName, x.SheetName))
            .ToDictionary(g => g.Key, g => string.Join("；", g.GroupBy(x => x.ByFileName).Select(by => $"{by.Count()} 人在更晚导入的「{by.Key}」里也有，以后者为准")));
        foreach (var (fileName, sheet) in files.SelectMany(f => f.Sheets.Select(sheet => (f.FileName, sheet))))
        {
            var skip = FrontlineSheetFiles.SkipReason(sheet, month);
            var notes = new[] { sheet.Note, superseded.GetValueOrDefault((fileName, sheet.SheetName)) }.Where(n => !string.IsNullOrEmpty(n)).ToList();
            result.Sheets.Add(new FrontlineSheetDto
            {
                FileName = fileName, SheetName = sheet.SheetName, Title = sheet.Title, Month = sheet.Month?.ToString("yyyy-MM"), Used = skip == null, People = sheet.People.Count, Note = notes.Count == 0 ? null : string.Join("；", notes),
                SkipReason = skip
            });
        }

        var (summaries, matched, unmatched) = await _systemDays.MatchAsync(period, FrontlineSystemDays.UsedPeople(files, period));
        result.OnlyInSheet.AddRange(unmatched.Select(u => new FrontlineUnmatchedDto { Name = u.Person.Name, Source = u.Source, Reason = u.Reason }));

        var ids = matched.Select(m => m.Employee.Id).Distinct().ToList();
        var (days, ourDays) = await _systemDays.LoadAsync(ids, period.DateFrom, period.DateTo);
        ourDays = await _systemDays.WithReviewAsync(ids, period.DateFrom, period.DateTo, days, ourDays, FrontlineSystemDays.ClerkMinutes(matched, summaries, ourDays));
        var decisions = await DecisionsAsync(period.DateFrom, period.DateTo, ids);

        foreach (var (person, source, employee) in matched)
        {
            var summary = summaries[employee.Id];
            var ours = ourDays.GetValueOrDefault(employee.Id) ?? new Dictionary<DateOnly, FrontlineOurDay>();
            var dto = new FrontlinePersonDto
            {
                EmployeeId = employee.Id, Name = employee.Name, WeComAccount = employee.FindExternalId(ExternalIdProvider.WeCom),
                Department = summary.DepartmentName, AttendanceGroup = summary.AttendanceGroupName, Source = source, SettlementMode = summary.SettlementMode
            };
            if (summary.SettlementMode == SettlementMode.Manual)
            {
                result.NotComparedPeople++;
                result.People.Add(dto);
                continue;
            }
            dto.Totals = FrontlineComparer.CompareTotals(person, ours, summary.Figures.TotalWorkMinutes, summary.Figures.OvertimeMinutes, summary.LeaveByType.Select(l => l.ToOutcome()).ToList(), items)
                .Select(t => new FrontlineTotalDto { Key = t.Key, Unit = t.Unit, TheirText = t.TheirText, Theirs = t.Theirs, Ours = t.Ours, Agree = t.Agree, Ignored = t.Ignored }).ToList();

            var differing = FrontlineComparer.CompareDays(person, ours, items).ToDictionary(d => d.Date);
            var decided = decisions.GetValueOrDefault(employee.Id) ?? new Dictionary<DateOnly, AttendanceCorrection>();
            foreach (var date in person.Days.Keys.OrderBy(d => d))
            {
                var cell = person.Days[date];
                var our = ours.GetValueOrDefault(date) ?? FrontlineOurDay.None;
                var figures = days.GetValueOrDefault((employee.Id, date))?.Figures;
                var day = new FrontlineDayDto
                {
                    Date = date, TheirText = cell.Text, TheirHours = cell.Hours, TheirMarks = cell.Marks, TheirOvertimeHours = person.OvertimeOn(date),
                    TheirLeaveHours = FrontlineComparer.ClerkLeaveHours(cell, person.OvertimeOn(date), our) is { } leave ? FrontlineComparer.Round(leave) : null,
                    OurDayKind = our.Kind, OurHours = our.WorkHours, OurOvertimeHours = our.OvertimeHours, TheirEffectiveOvertime = FrontlineComparer.ClerkOvertime(cell, person.OvertimeOn(date), our),
                    OvertimeBasis = our.OvertimeBasis, OurOvertimeCounted = our.OvertimeCounted, OurLeaves = LeavesOn(days.GetValueOrDefault((employee.Id, date))), OurAbsentMinutes = our.AbsentMinutes, OurPending = our.Pending,
                    Issues = differing.TryGetValue(date, out var diff) ? diff.Issues : FrontlineDayIssue.None,
                    OurIssueFlags = figures?.IssueFlags ?? AttendanceIssueFlags.None, OurLateMinutes = figures?.LateMinutes ?? 0,
                    OurEarlyLeaveMinutes = figures?.EarlyLeaveMinutes ?? 0, OurPunchCount = figures?.PunchCount ?? 0
                };
                var choice = FrontlineComparer.ClerkChoice(cell, person.OvertimeOn(date), our, AdoptClerkOvertime, keepSystemLeaveType);
                day.CanUseClerk = choice.Unavailable == ClerkChoiceUnavailable.None;
                day.ClerkUnavailable = choice.Unavailable;
                day.ClerkAddsWorkday = choice.WorkdayShiftId != null;
                if (decided.TryGetValue(date, out var correction))
                {
                    var (decision, matches) = correction.ReadPayload() switch
                    {
                        ClerkDayPayload p => (FrontlineDecision.UseClerk, p.Matches(cell.Hours, cell.Marks, person.OvertimeOn(date), SystemHasLeave(days.GetValueOrDefault((employee.Id, date))))),
                        KeepSystemPayload p => (FrontlineDecision.KeepSystem, p.Matches(cell.Hours, cell.Marks, person.OvertimeOn(date))),
                        _ => (FrontlineDecision.None, true)
                    };
                    day.Decision = decision;
                    day.DecisionStale = !matches;
                }
                dto.Days.Add(day);
            }
            dto.PendingDays = dto.Days.Count(d => d.Issues != FrontlineDayIssue.None && (d.Decision == FrontlineDecision.None || d.DecisionStale));
            if (dto.PendingDays > 0 || dto.Totals.Any(t => !t.Agree)) result.DifferPeople++;
            else result.AgreePeople++;
            result.People.Add(dto);
        }
        if (withEvidence)
        {
            var keys = result.People.SelectMany(p => p.Days.Where(d => d.Issues != FrontlineDayIssue.None).Select(d => (p.EmployeeId, d.Date))).ToList();
            var evidence = await _evidence.LoadAsync(keys, days);
            foreach (var p in result.People)
            foreach (var d in p.Days)
            {
                if (!evidence.TryGetValue((p.EmployeeId, d.Date), out var e)) continue;
                (d.OurShiftName, d.OurFirstPunchLocal, d.OurLastPunchLocal) = (e.ShiftName, e.FirstPunchLocal, e.LastPunchLocal);
            }
        }
        result.People = result.People.OrderByDescending(p => p.PendingDays).ThenBy(p => p.Source).ThenBy(p => p.Name).ToList();
        return result;
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task DecideAsync(string code, FrontlineDecisionBatchInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var keepSystemLeaveType = KeepSystemLeaveType(input.CompareItems);
        foreach (var item in input.Items) await DecideOneAsync(period, item, keepSystemLeaveType);
    }

    /// <summary>以文员为准时不采用文员的加班行：加班由加班核对定，这里只取正班行与符号。</summary>
    private const bool AdoptClerkOvertime = false;

    /// <summary>没勾假别时，以文员为准的天假别照系统。</summary>
    private static bool KeepSystemLeaveType(FrontlineCompareItems items) => !items.HasFlag(FrontlineCompareItems.LeaveType);

    private async Task DecideOneAsync(AttendancePeriod period, FrontlineDecisionInput input, bool keepSystemLeaveType)
    {
        if (input.Date < period.DateFrom || input.Date > period.DateTo)
            throw new UserFriendlyException($"{input.Date:yyyy-MM-dd} 不在周期 {period.Code} 内");
        await _employees.GetAsync(input.EmployeeId);
        var overtime = Math.Max(0m, input.Overtime);
        CorrectionPayload payload = input.Decision switch
        {
            FrontlineDecision.UseClerk => await ClerkPayloadAsync(input, overtime, keepSystemLeaveType),
            FrontlineDecision.KeepSystem => new KeepSystemPayload(input.Hours, input.Marks, input.Text, input.Source, overtime),
            _ => throw new ArgumentOutOfRangeException(nameof(input), input.Decision, null)
        };
        foreach (var previous in await ActiveDecisionsAsync(input.EmployeeId, input.Date))
            await _correctionManager.RevokeAsync(previous, CurrentUser.Id, "一线人员对账改选");
        var reason = input.Decision == FrontlineDecision.UseClerk ? "一线人员对账：以文员表为准" : "一线人员对账：以系统为准";
        await _correctionManager.CreateAsync(new CorrectionDraft(input.EmployeeId, input.Date, input.Date, payload, reason), Array.Empty<CorrectionAttachmentSource>());
    }

    [Authorize(AttendancePermissions.Corrections.Revoke)]
    public virtual async Task RevokeAsync(string code, FrontlineRevokeInput input)
    {
        await _manager.GetRequiredAsync(code);
        var active = await ActiveDecisionsAsync(input.EmployeeId, input.Date);
        if (active.Count == 0) throw new BusinessException(AttendanceErrorCodes.CorrectionNothingToRevoke);
        foreach (var decision in active) await _correctionManager.RevokeAsync(decision, CurrentUser.Id, "解除一线人员对账的选择");
    }

    private async Task<List<AttendanceCorrection>> ActiveDecisionsAsync(Guid employeeId, DateOnly date)
        => (await _corrections.GetListByEmployeeAsync(employeeId, date, date, activeOnly: true))
            .Where(c => c.Kind is CorrectionKind.ClerkDay or CorrectionKind.KeepSystem && c.DateFrom == date).ToList();

    /// <summary>每人每天最新的一条选择。</summary>
    private async Task<Dictionary<Guid, Dictionary<DateOnly, AttendanceCorrection>>> DecisionsAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> employeeIds)
    {
        var ids = employeeIds.ToHashSet();
        return (await _corrections.GetListInRangeAsync(from, to, activeOnly: true))
            .Where(c => c.Kind is CorrectionKind.ClerkDay or CorrectionKind.KeepSystem && ids.Contains(c.EmployeeId))
            .GroupBy(c => c.EmployeeId)
            .ToDictionary(g => g.Key, g => g.GroupBy(c => c.DateFrom).ToDictionary(d => d.Key, d => d.OrderByDescending(c => c.CreationTime).First()));
    }

    /// <summary>与比对页同一个判断：这一格这天能不能以文员为准；能的话记下要不要一并排上班。</summary>
    private async Task<ClerkDayPayload> ClerkPayloadAsync(FrontlineDecisionInput input, decimal overtime, bool keepSystemLeaveType)
    {
        var (_, ourDays) = await _systemDays.LoadAsync(new[] { input.EmployeeId }, input.Date, input.Date);
        var our = ourDays.GetValueOrDefault(input.EmployeeId)?.GetValueOrDefault(input.Date) ?? FrontlineOurDay.None;
        var choice = FrontlineComparer.ClerkChoice(new FrontlineCell(input.Text, input.Hours, input.Marks), overtime, our, AdoptClerkOvertime, keepSystemLeaveType);
        return choice.Unavailable switch
        {
            ClerkChoiceUnavailable.None => new ClerkDayPayload(input.Hours, input.Marks, input.Text, input.Source, overtime, choice.WorkdayShiftId, AdoptOvertime: AdoptClerkOvertime,
                OvertimeFedRegular: ClerkDayOverride.OvertimeFeedsRegular(input.Hours, overtime, our.Workday, our.RegularMinutes, our.WorkHours, our.WholeDayOvertime), KeepSystemLeaveType: keepSystemLeaveType),
            ClerkChoiceUnavailable.Cell => throw new BusinessException(AttendanceErrorCodes.FrontlineCannotUseClerk).WithData("Text", input.Text.Length == 0 ? "空" : input.Text),
            var reason => throw new BusinessException(AttendanceErrorCodes.FrontlineClerkDayUnavailable)
                .WithData("Date", input.Date.ToString("yyyy-MM-dd")).WithData("Reason", UnavailableText(reason))
        };
    }

    private static string UnavailableText(ClerkChoiceUnavailable reason) => reason switch
    {
        ClerkChoiceUnavailable.NoSchedule => "系统这天没有排班，请先排班",
        ClerkChoiceUnavailable.MarksOnOffDay => "系统这天不上班，文员只写了旷工、事假或调休",
        ClerkChoiceUnavailable.NoWorkdayShift => "系统这天不上班，本组取不到平时上班的班次，没法一并排上班",
        ClerkChoiceUnavailable.ScheduleOverridden => "HR 已在排班里单独给这个人这天排过",
        ClerkChoiceUnavailable.OvertimeNotCounted => "系统这天不上班，文员只记了加班，本组没开统计加班",
        ClerkChoiceUnavailable.OvertimeIgnored => "系统这天不上班，文员只记了加班，而以文员为准不采用加班（没勾加班，或加班以加班核对为准）",
        _ => reason.ToString()
    };

    /// <summary>系统当天以文员为准之前有没有请假：套用了以文员为准时看原算值。</summary>
    private static bool SystemHasLeave(AttendanceDay? day) => day != null && (day.HasRawFigures ? day.RawFigures : day.Figures).LeaveMinutes > 0;

    private static List<FrontlineLeaveDto> LeavesOn(AttendanceDay? day)
        => day == null ? new List<FrontlineLeaveDto>() : day.AppliedRequests
            .Where(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType.HasValue && a.EffectiveMinutes > 0)
            .GroupBy(a => a.LeaveType!.Value)
            .Select(g => new FrontlineLeaveDto { LeaveType = g.Key, Minutes = g.Sum(a => a.EffectiveMinutes) }).ToList();
}
