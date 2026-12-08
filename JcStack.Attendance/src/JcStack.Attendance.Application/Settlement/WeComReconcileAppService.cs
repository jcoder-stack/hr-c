using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement.WeComReconcile;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class WeComReconcileAppService : AttendanceAppService, IWeComReconcileAppService
{
    private readonly PeriodManager _manager;
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IEmployeeRepository _employees;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly PeriodFreshnessChecker _freshness;
    private readonly WeComMonthlyReportReader _reader;
    private readonly ReconcileSnapshotStore _store;

    public WeComReconcileAppService(PeriodManager manager, IEmployeePeriodSummaryRepository summaries, IEmployeeRepository employees,
        IAttendanceDayRepository days, IEmployeeDayScheduleRepository schedules, PeriodFreshnessChecker freshness, WeComMonthlyReportReader reader,
        ReconcileSnapshotStore store)
    {
        _manager = manager; _summaries = summaries; _employees = employees; _days = days; _schedules = schedules; _freshness = freshness; _reader = reader;
        _store = store;
    }

    public virtual async Task<WeComReconcileResultDto> GetAsync(string code)
    {
        var period = await _manager.GetRequiredAsync(code);
        var snapshot = await _store.FindAsync(period.Code, ReconcileSnapshotKind.WeComReport);
        if (snapshot == null) return new WeComReconcileResultDto { PeriodCode = period.Code };
        return await CompareAsync(period, WeComReportSnapshot.Deserialize(snapshot.Payload), snapshot);
    }

    public virtual async Task<WeComReconcileResultDto> ReconcileAsync(string code, WeComReconcileInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        if (period.SummarizedAtUtc == null)
            throw new BusinessException(AttendanceErrorCodes.WeComReconcileNotSummarized).WithData("Code", period.Code);

        var bytes = await ImportUploadReader.ReadAsync(input.File, AttendanceConsts.MaxImportFileBytes)
                    ?? throw new BusinessException(AttendanceErrorCodes.ImportFileTooLarge);
        var report = _reader.Read(new MemoryStream(bytes));
        var snapshot = await _store.SaveAsync(period.Code, ReconcileSnapshotKind.WeComReport, new[] { input.File.FileName ?? "" }, WeComReportSnapshot.Serialize(report));
        return await CompareAsync(period, report, snapshot);
    }

    private async Task<WeComReconcileResultDto> CompareAsync(AttendancePeriod period, WeComMonthlyReport report, ReconcileSnapshot snapshot)
    {
        var summaries = await _summaries.GetListByPeriodAsync(period.Id);
        var employees = (await _employees.GetListByIdsAsync(summaries.Select(s => s.EmployeeId).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        var rows = summaries.Where(s => employees.ContainsKey(s.EmployeeId))
            .Select(s => (Summary: s, Employee: employees[s.EmployeeId], Account: employees[s.EmployeeId].FindExternalId(ExternalIdProvider.WeCom)))
            .ToList();
        var byAccount = rows.Where(r => !string.IsNullOrEmpty(r.Account))
            .GroupBy(r => r.Account!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var matched = report.People.Where(p => byAccount.ContainsKey(p.Account)).Select(p => (Person: p, Ours: byAccount[p.Account])).ToList();
        var lateEarly = await CountLateEarlyDaysAsync(period, matched.Select(m => m.Ours.Summary).ToList());

        var result = new WeComReconcileResultDto
        {
            PeriodCode = period.Code, FileName = snapshot.FileNames, SavedAtUtc = snapshot.SavedAtUtc, SavedByName = await _store.SavedByNameAsync(snapshot),
            SummarizedAtUtc = period.SummarizedAtUtc,
            SummaryOutdated = await _freshness.IsSummaryOutdatedAsync(period), ReportPeople = report.People.Count,
            NotComparedColumns = report.NotComparedColumns.ToList(), UnknownColumns = report.UnknownColumns.ToList()
        };
        var columns = report.Columns.ToDictionary(c => c.Key, c => new WeComReconcileColumnDto { Key = c.Key, Unit = c.Unit });
        var precision = report.Columns.ToDictionary(c => c.Key, report.PrecisionOf);

        foreach (var (person, ours) in matched)
        {
            var (late, early) = lateEarly.GetValueOrDefault(ours.Summary.EmployeeId);
            var side = new WeComReconcileOurSide(ours.Summary.SettlementMode, ours.Summary.Figures,
                ours.Summary.LeaveByType.Select(l => l.ToOutcome()).ToList(), late, early);
            var cells = WeComReportComparer.Compare(person, side, report.Columns, c => precision[c.Key]);
            foreach (var cell in cells) Tally(columns[cell.Column.Key], cell);

            if (side.Mode == SettlementMode.Manual) result.NotComparedPeople++;
            else if (cells.Any(c => c.Status is WeComReconcileCellStatus.Differ or WeComReconcileCellStatus.Unreadable)) result.DifferPeople++;
            else result.AgreePeople++;

            result.People.Add(new WeComReconcilePersonDto
            {
                EmployeeId = ours.Employee.Id, Account = person.Account, Name = ours.Employee.Name,
                Department = ours.Summary.DepartmentName ?? person.Department, SettlementMode = side.Mode,
                Cells = cells.Where(c => c.Status != WeComReconcileCellStatus.Agree).Select(ToDto).ToList()
            });
        }
        result.People = result.People
            .OrderByDescending(p => p.Cells.Count(c => c.Status is WeComReconcileCellStatus.Differ or WeComReconcileCellStatus.Unreadable))
            .ThenBy(p => p.Account, StringComparer.OrdinalIgnoreCase).ToList();
        result.Columns = report.Columns.Select(c => columns[c.Key]).ToList();

        result.OnlyInWeCom = report.People.Where(p => !byAccount.ContainsKey(p.Account))
            .Select(p => new WeComReconcileWhoDto { Account = p.Account, Name = p.Name, Department = p.Department }).ToList();
        var reported = report.People.Select(p => p.Account).ToHashSet(StringComparer.OrdinalIgnoreCase);
        result.OnlyInHrc = rows.Where(r => string.IsNullOrEmpty(r.Account) || !reported.Contains(r.Account))
            .Select(r => new WeComReconcileWhoDto { EmployeeId = r.Employee.Id, Account = r.Account, Name = r.Employee.Name, Department = r.Summary.DepartmentName })
            .OrderBy(w => w.Department).ThenBy(w => w.Name).ToList();
        return result;
    }

    /// <summary>企微「迟到次数」按天计；只为有迟到或早退分钟的人取逐日结果，不为全员取。</summary>
    private async Task<Dictionary<Guid, (int Late, int Early)>> CountLateEarlyDaysAsync(AttendancePeriod period, List<EmployeePeriodSummary> summaries)
    {
        var ids = summaries.Where(s => s.SettlementMode != SettlementMode.Manual && (s.Figures.LateMinutes > 0 || s.Figures.EarlyLeaveMinutes > 0))
            .Select(s => s.EmployeeId).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, (int, int)>();
        var days = (await _days.GetListByEmployeesAsync(ids, period.DateFrom, period.DateTo)).ToLookup(d => d.EmployeeId);
        var schedules = (await _schedules.GetListByEmployeesAsync(ids, period.DateFrom, period.DateTo)).ToLookup(s => s.EmployeeId);
        return ids.ToDictionary(id => id, id => PeriodSummarizer.LateEarlyDays(schedules[id], days[id]));
    }

    private static void Tally(WeComReconcileColumnDto column, WeComReconcileCell cell)
    {
        switch (cell.Status)
        {
            case WeComReconcileCellStatus.Agree: column.Agree++; break;
            case WeComReconcileCellStatus.NotComparedSettlement: column.NotCompared++; return;
            default: column.Differ++; break;
        }
        column.TheirsTotal += cell.Theirs ?? 0;
        column.OursTotal += cell.Ours ?? 0;
    }

    private static WeComReconcileCellDto ToDto(WeComReconcileCell c) => new()
    {
        Column = c.Column.Key, Unit = c.Column.Unit, Status = c.Status, TheirText = c.TheirText,
        Theirs = c.Theirs, Ours = c.Ours, TheirHours = c.TheirHours, OurHours = c.OurHours
    };
}
