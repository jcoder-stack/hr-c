using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Distributed;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Caching;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class PeriodAppService : AttendanceAppService, IPeriodAppService
{
    private readonly PeriodManager _manager;
    private readonly IAttendancePeriodRepository _periods;
    private readonly RecalculationRunManager _runManager;
    private readonly IImportBatchRepository _batches;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IDepartmentRepository _departments;
    private readonly IEmployeeRepository _employees;
    private readonly SetupIssueFinder _finder;
    private readonly IUserDisplayNameResolver _userNames;
    private readonly IPeriodInspectionRepository _inspections;
    private readonly IBackgroundJobManager _jobs;
    private readonly IDistributedCache<PeriodInspectionPendingItem> _pendingInspections;
    private readonly IAttendanceDayRepository _days;
    private readonly PeriodFreshnessChecker _freshness;
    private readonly WeComNoRecordFinder _noRecords;

    public PeriodAppService(PeriodManager manager, IAttendancePeriodRepository periods, RecalculationRunManager runManager, IImportBatchRepository batches,
        IEmployeeDayScheduleRepository schedules, IDepartmentRepository departments, IEmployeeRepository employees, SetupIssueFinder finder, IUserDisplayNameResolver userNames,
        IPeriodInspectionRepository inspections, IBackgroundJobManager jobs, IDistributedCache<PeriodInspectionPendingItem> pendingInspections, IAttendanceDayRepository days, PeriodFreshnessChecker freshness, WeComNoRecordFinder noRecords)
    {
        _manager = manager; _periods = periods; _runManager = runManager; _batches = batches;
        _schedules = schedules; _departments = departments; _employees = employees; _finder = finder; _userNames = userNames;
        _inspections = inspections; _jobs = jobs; _pendingInspections = pendingInspections; _days = days; _freshness = freshness; _noRecords = noRecords;
    }

    public virtual async Task<ListResultDto<PeriodDto>> GetListAsync(DateOnly? from, DateOnly? to)
    {
        var periods = await _manager.EnsurePeriodsAsync();
        var filtered = periods.Where(p => (!from.HasValue || p.DateTo >= from.Value) && (!to.HasValue || p.DateFrom <= to.Value)).ToList();
        return new ListResultDto<PeriodDto>(ObjectMapper.Map<List<AttendancePeriod>, List<PeriodDto>>(filtered));
    }

    public virtual async Task<PeriodWorkbenchDto> GetAsync(string code)
    {
        var period = await GetPeriodAsync(code);
        var wb = new PeriodWorkbenchDto();
        ObjectMapper.Map<AttendancePeriod, PeriodDto>(period, wb);

        var operatorIds = new[] { period.ClosedBy, period.ReopenedBy }.Where(id => id.HasValue).Select(id => id!.Value).ToList();
        if (operatorIds.Count > 0)
        {
            var names = await _userNames.ResolveAsync(operatorIds);
            if (period.ClosedBy.HasValue) wb.ClosedByName = names.GetValueOrDefault(period.ClosedBy.Value);
            if (period.ReopenedBy.HasValue) wb.ReopenedByName = names.GetValueOrDefault(period.ReopenedBy.Value);
        }

        wb.ImportCoverage = await BuildImportCoverageAsync(period);

        var freshness = await _freshness.CheckAsync(period);
        if (freshness.LastRun is { } lastRun)
        {
            wb.LastRunId = lastRun.Id; wb.LastRunStatus = lastRun.Status;
            wb.LastRunSucceeded = lastRun.Succeeded; wb.LastRunFailed = lastRun.Failed; wb.LastRunSkipped = lastRun.Skipped; wb.LastRunTotalDays = lastRun.TotalDays;
        }
        wb.ConfigChangedAtUtc = freshness.ConfigChangedAtUtc;
        wb.ConfigChangedSinceLastRun = freshness.ConfigChangedSinceLastRun;
        wb.ImportedSinceLastRun = freshness.ImportedSinceLastRun;
        if (!period.IsClosed) wb.RosterMissingMonths = (await _manager.GetRosterMissingMonthsAsync(period)).ToList();
        wb.UncalculatedDays = freshness.UncalculatedDays;

        wb.ScheduledWorkdays = await _schedules.CountWorkdaysAsync(period.DateFrom, period.DateTo);
        wb.ScheduledEmployees = await _schedules.CountScheduledEmployeesAsync(period.DateFrom, period.DateTo);

        var inspection = await _inspections.FindByCodeAsync(period.Code);
        if (inspection == null)
        {
            // 历史周期有几十个，迁移时全量预热既慢又大多没人看；按需自举：谁打开谁排一次巡检，
            // 前端看到 InspectedAtUtc 为空就知道还在巡检中，会按秒轮询。巡检作业若一直失败，快照永远不出现，
            // 不去重就会按轮询频率无限堆 AbpBackgroundJobs 行；标记过期后自愈重排，不需要与作业结果联动
            if (await _pendingInspections.GetAsync(period.Code) == null)
            {
                await _jobs.EnqueueAsync(new InspectPeriodArgs(CurrentTenant.Id, period.Code));
                await _pendingInspections.SetAsync(period.Code, new PeriodInspectionPendingItem(),
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) });
            }
            // 键补齐成快照的形状，前端不必区分「还没巡检」与「巡检出来是 0」两种字典
            wb.SetupIssues = Enum.GetValues<SetupIssueType>().ToDictionary(t => t, _ => 0);
            wb.IssueTypeCounts = IssueTypeCounts(null);
            return wb;
        }

        wb.InspectedAtUtc = inspection.InspectedAtUtc;
        wb.InspectionProbeFailed = inspection.ProbeFailed;
        wb.IssueDays = inspection.IssueDays;
        wb.IssueTypeCounts = IssueTypeCounts(inspection.IssueTypeCounts);
        wb.IssueEmployees = inspection.IssueEmployees;
        wb.SetupIssues = inspection.SetupIssueCounts;

        return wb;
    }

    /// <summary>每个种类都出一项，没导过的项只有 Kind，让前端能把「没导过」与「导了一半」分开显示。</summary>
    private async Task<List<ImportCoverageDto>> BuildImportCoverageAsync(AttendancePeriod period)
    {
        var coverage = (await _batches.GetCoverageAsync(period.DateFrom, period.DateTo)).ToDictionary(c => c.Kind);
        var result = new List<ImportCoverageDto>();
        foreach (var kind in Enum.GetValues<ImportKind>().Where(k => k.AffectsCalculation()))
        {
            if (!coverage.TryGetValue(kind, out var c)) { result.Add(new ImportCoverageDto { Kind = kind }); continue; }
            var dto = new ImportCoverageDto { Kind = kind, CoveredFrom = c.CoveredFrom, CoveredThrough = c.CoveredThrough, LastBatchId = c.LastBatchId, LastBatchAtUtc = c.LastBatchAtUtc };
            // 覆盖情况来自「与本期相交的最新批次」，跳过数也要按同一批次取，否则两个数字对不上同一次导入
            var latest = await _batches.FindLatestIntersectingAsync(kind, period.DateFrom, period.DateTo);
            if (latest != null)
                dto.SkippedNotInRoster = await _batches.GetSkipCountAsync(latest.Id, ImportSkipReason.AccountNotInRoster)
                                         + await _batches.GetSkipCountAsync(latest.Id, ImportSkipReason.AccountNotBound);
            result.Add(dto);
        }
        return result;
    }

    /// <summary>键补齐成每种异常类型都有，前端不必区分「还没巡检」「旧快照没这一项」与「巡检出来是 0」。</summary>
    private static Dictionary<AttendanceIssueFlags, int> IssueTypeCounts(IReadOnlyDictionary<AttendanceIssueFlags, int>? counts)
        => Enum.GetValues<AttendanceIssueFlags>().Where(f => f != AttendanceIssueFlags.None)
            .ToDictionary(f => f, f => counts != null && counts.TryGetValue(f, out var count) ? count : 0);

    public virtual async Task<PeriodCloseReadinessDto> GetCloseReadinessAsync(string code)
    {
        var period = await GetPeriodAsync(code);
        var blockers = await _manager.GetCloseBlockersAsync(period);
        var wb = await GetAsync(code);
        var issueRows = await _days.GetIssuesAsync(new IssueQuery { From = period.DateFrom, To = period.DateTo }, reviewed: false, null, 0, int.MaxValue);
        var mismatches = await _days.GetShiftMismatchDaysAsync(period.DateFrom, period.DateTo, null);
        var noRecords = await _noRecords.FindAsync(period);
        return new PeriodCloseReadinessDto
        {
            Code = period.Code,
            CanClose = blockers.Count == 0,
            Blockers = blockers.Select(b => new PeriodCloseBlockerDto { Kind = b.Kind, RunId = b.RunId }).ToList(),
            UncalculatedDays = wb.UncalculatedDays,
            UnreviewedEmployees = issueRows.Select(r => r.Day.EmployeeId).Distinct().Count(),
            ShiftMismatchPendingEmployees = mismatches.Select(m => m.EmployeeId).Distinct().Count(),
            ShiftMismatchPendingDays = mismatches.Count,
            WeComNoRecordEmployees = noRecords.PendingPeople,
            WeComNoRecordDays = noRecords.PendingDays.Count(),
            // 登记为忽略是 HR 有意的配置，只提示，不算待处理的配置问题
            SetupIssueCount = wb.SetupIssues.Where(kv => kv.Key != SetupIssueType.IgnoredRuleName).Sum(kv => kv.Value),
            ConfigChangedSinceLastRun = wb.ConfigChangedSinceLastRun,
            ImportedSinceLastRun = wb.ImportedSinceLastRun
        };
    }

    [Authorize(AttendancePermissions.Periods.Summarize)]
    public virtual async Task<SummarizeResultDto> SummarizeAsync(string code)
    {
        var period = await GetPeriodAsync(code);
        var outcome = await _manager.SummarizeAsync(period);
        await EnqueueInspectionAsync(period);
        return ToDto(outcome);
    }

    [Authorize(AttendancePermissions.Periods.Close)]
    public virtual async Task<SummarizeResultDto> CloseAsync(string code)
    {
        var period = await GetPeriodAsync(code);
        var outcome = await _manager.CloseAsync(period, CurrentUser.Id);
        await EnqueueInspectionAsync(period);
        return ToDto(outcome);
    }

    [Authorize(AttendancePermissions.Periods.Reopen)]
    public virtual async Task<PeriodDto> ReopenAsync(string code, ReopenPeriodInput input)
    {
        var period = await GetPeriodAsync(code);
        await _manager.ReopenAsync(period, CurrentUser.Id, input.Reason);
        await EnqueueInspectionAsync(period);
        return ObjectMapper.Map<AttendancePeriod, PeriodDto>(period);
    }

    [Authorize(AttendancePermissions.Calculation.Recalculate)]
    public virtual async Task<RecalculationRunDto> RecalculateAsync(string code, RecalculatePeriodInput input)
    {
        var period = await GetPeriodAsync(code);
        var started = await _runManager.StartAsync(period.DateFrom, period.DateTo, input.EmployeeIds);
        // 重算开始时排班已经重生成，配置异常计数这时就能刷新；异常日计数要等所有员工作业跑完，
        // 由 RecalculateEmployeesJob 在整个 Run 完成时再入队一次
        await EnqueueInspectionAsync(period);
        return ObjectMapper.Map<RecalculationRun, RecalculationRunDto>(started);
    }

    [Authorize(AttendancePermissions.Periods.Inspect)]
    public virtual async Task InspectAsync(string code)
    {
        var period = await GetPeriodAsync(code);
        await EnqueueInspectionAsync(period);
    }

    public virtual async Task<SetupIssueListDto> GetSetupIssuesAsync(string code, GetSetupIssueListInput input)
    {
        var period = await GetPeriodAsync(code);
        var employeeIds = input.DepartmentId.HasValue
            ? await DepartmentScope.ResolveEmployeeIdsAsync(_departments, _employees, input.DepartmentId.Value, input.IncludeSubDepartments)
            : null;
        if (input.EmployeeId.HasValue)
            employeeIds = employeeIds == null || employeeIds.Contains(input.EmployeeId.Value) ? new List<Guid> { input.EmployeeId.Value } : new List<Guid>();
        var scan = await _finder.FindAsync(period, input.Type, employeeIds);
        return new SetupIssueListDto { Items = scan.Items, ProbeFailed = scan.ProbeFailed };
    }

    private Task EnqueueInspectionAsync(AttendancePeriod period)
        => _jobs.EnqueueAsync(new InspectPeriodArgs(CurrentTenant.Id, period.Code));

    private async Task<AttendancePeriod> GetPeriodAsync(string code)
    {
        PeriodCalendar.Parse(code);
        var period = await _periods.FindByCodeAsync(code);
        if (period != null) return period;
        // 新周期可能尚未派生，只在按码找不到时才补齐
        var periods = await _manager.EnsurePeriodsAsync();
        return periods.FirstOrDefault(p => p.Code == code) ?? throw new BusinessException(AttendanceErrorCodes.PeriodNotFound).WithData("Code", code);
    }

    private static SummarizeResultDto ToDto(SummarizeOutcome outcome) => new() { Employees = outcome.Employees, Changed = outcome.Changed, UncalculatedDays = outcome.UncalculatedDays };
}
