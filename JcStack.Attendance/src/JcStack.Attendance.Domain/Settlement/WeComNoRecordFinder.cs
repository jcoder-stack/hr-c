using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Timing;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>一个周期里企微没有日报的旷工日：逐日判定，以及按状态合成的段。</summary>
public sealed record WeComNoRecordResult(IReadOnlyList<WeComNoRecordDay> Days, IReadOnlyList<WeComNoRecordSpan> Pending, IReadOnlyList<WeComNoRecordSpan> Confirmed)
{
    public static readonly WeComNoRecordResult Empty = new([], [], []);

    public IEnumerable<WeComNoRecordDay> PendingDays => Days.Where(d => d.State == WeComNoRecordState.Pending);

    public int PendingPeople => PendingDays.Select(d => d.EmployeeId).Distinct().Count();
}

/// <summary>日报缺失之前，企微最后一次给出的规则。</summary>
public sealed record WeComPreviousRule(string Name, long? WeComRuleId);

/// <summary>企微没有日报的旷工日的唯一查询入口：只读，载入数据后交 <see cref="WeComNoRecord"/> 判定。</summary>
public class WeComNoRecordFinder : DomainService
{
    private readonly PeriodManager _periods;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeRuleObservationRepository _observations;
    private readonly IPunchRecordRepository _punches;
    private readonly IEmployeeRepository _employees;
    private readonly IWeComMemberPresenceRepository _presences;
    private readonly ICorrectionRepository _corrections;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public WeComNoRecordFinder(PeriodManager periods, IAttendanceDayRepository days, IEmployeeRuleObservationRepository observations, IPunchRecordRepository punches,
        IEmployeeRepository employees, IWeComMemberPresenceRepository presences, ICorrectionRepository corrections, ITenantTimeZoneProvider tenantTimeZone)
    {
        _periods = periods; _days = days; _observations = observations; _punches = punches;
        _employees = employees; _presences = presences; _corrections = corrections; _tenantTimeZone = tenantTimeZone;
    }

    /// <summary>判定这个周期；<paramref name="employeeIds"/> 为 null 不限人，按人查与全员查的结果一致。</summary>
    [DisableEntityChangeTracking]
    public virtual async Task<WeComNoRecordResult> FindAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        if (period.IsClosed || employeeIds is { Count: 0 }) return WeComNoRecordResult.Empty;
        var today = await _periods.GetTodayAsync();
        var from = period.DateFrom;
        var to = period.DateTo >= today ? today.AddDays(-1) : period.DateTo;
        if (from > to) return WeComNoRecordResult.Empty;

        var reported = (await _observations.GetApiObservedDatesAsync(from, to, Array.Empty<Guid>())).ToHashSet();
        if (reported.Count == 0) return WeComNoRecordResult.Empty;

        var allDays = await _days.GetIssueAnalysisDaysAsync(from, to, issuesOnly: false, employeeIds);
        // 只有这些人可能列出；逐人判定互不影响，其余数据都只为他们查
        var candidates = allDays.Where(d => d is { AbsentMinutes: > 0, PunchCount: 0 } && reported.Contains(d.Date)).Select(d => d.EmployeeId).ToHashSet();
        if (candidates.Count == 0) return WeComNoRecordResult.Empty;
        var days = allDays.Where(d => candidates.Contains(d.EmployeeId)).ToList();

        var input = new WeComNoRecordInput(days,
            (await _observations.GetObservedDaysAsync(from, to, candidates)).ToHashSet(),
            reported,
            await GetPresentAsync(candidates),
            await GetCorrectionsAsync(candidates, from, to),
            Array.Empty<ClosedRange>(),
            await GetSilentAsync(days, candidates, from, to));
        var judged = WeComNoRecord.Judge(input);
        return new WeComNoRecordResult(judged,
            WeComNoRecord.Spans(input, judged, WeComNoRecordState.Pending),
            WeComNoRecord.Spans(input, judged, WeComNoRecordState.Confirmed));
    }

    /// <summary>每段之前最近一次观测到的企微规则，键是（员工, 段起始日）；没有观测的不在里面。</summary>
    [DisableEntityChangeTracking]
    public virtual async Task<Dictionary<(Guid EmployeeId, DateOnly From), WeComPreviousRule>> PreviousRulesAsync(IReadOnlyCollection<WeComNoRecordSpan> spans)
    {
        var result = new Dictionary<(Guid EmployeeId, DateOnly From), WeComPreviousRule>();
        foreach (var start in spans.GroupBy(s => s.From))
            foreach (var latest in await _observations.GetLatestBeforeAsync(start.Select(s => s.EmployeeId).ToHashSet(), start.Key))
                result[(latest.EmployeeId, start.Key)] = new WeComPreviousRule(latest.RuleName, latest.WeComRuleId);
        return result;
    }

    private async Task<HashSet<Guid>> GetPresentAsync(HashSet<Guid> candidates)
    {
        var accounts = (await _employees.GetListByIdsAsync(candidates, includeDetails: true))
            .Select(e => (e.Id, Account: e.FindExternalId(ExternalIdProvider.WeCom)))
            .Where(x => x.Account != null).ToList();
        var present = (await _presences.GetByAccountsAsync(accounts.Select(x => x.Account!).ToList()))
            .Where(p => p.MissingSinceUtc == null).Select(p => p.Account).ToHashSet(StringComparer.Ordinal);
        return accounts.Where(x => present.Contains(x.Account!)).Select(x => x.Id).ToHashSet();
    }

    private async Task<List<AttendanceCorrection>> GetCorrectionsAsync(HashSet<Guid> candidates, DateOnly from, DateOnly to)
        => candidates.Count == 1
            ? await _corrections.GetListByEmployeeAsync(candidates.Single(), from, to, activeOnly: true)
            : (await _corrections.GetListInRangeAsync(from, to, activeOnly: true)).Where(c => candidates.Contains(c.EmployeeId)).ToList();

    private async Task<HashSet<Guid>> GetSilentAsync(List<IssueAnalysisDay> days, HashSet<Guid> candidates, DateOnly from, DateOnly to)
    {
        var zone = await _tenantTimeZone.GetAsync();
        var punched = await _punches.GetEmployeeIdsWithPunchesAsync(LocalTime.ToUtc(from, TimeSpan.Zero, zone), LocalTime.ToUtc(to.AddDays(1), TimeSpan.Zero, zone), candidates);
        return IssueAnalysis.Silent(days, punched.ToHashSet()).Select(s => s.EmployeeId).ToHashSet();
    }
}
