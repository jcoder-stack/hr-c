using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Correction.BulkExcuse;
using JcStack.Attendance.Correction.BulkMakeup;
using JcStack.Attendance.Periods;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Calculation;

public interface IAttendanceDayRepository : IBasicRepository<AttendanceDay, Guid>
{
    Task<AttendanceDay?> FindAsync(Guid employeeId, DateOnly date, CancellationToken cancellationToken = default);
    Task<List<AttendanceDay>> GetListAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<AttendanceDay>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>区间内判出班次与打卡不符的日子（员工、日期）；<paramref name="employeeIds"/> 为 null 不限人。</summary>
    Task<List<(Guid EmployeeId, DateOnly Date)>> GetShiftMismatchDaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, CancellationToken cancellationToken = default);
    /// <summary>
    /// IssueFlags != None 的日；<paramref name="reviewed"/> 为空表示不按复核筛。
    /// <paramref name="sorting"/> 只认 date、employeeName、departmentName、attendanceGroupName（可带 desc），其余回落到 Date、EmployeeId。
    /// </summary>
    Task<List<IssueDayRow>> GetIssuesAsync(IssueQuery query, bool? reviewed, string? sorting, int skipCount, int maxResultCount, CancellationToken cancellationToken = default);
    Task<long> GetIssueCountAsync(IssueQuery query, bool? reviewed, CancellationToken cancellationToken = default);
    /// <summary>
    /// 按员工聚合的异常日汇总，默认未复核天数多的在前、其次异常天数多的。
    /// <paramref name="reviewed"/> 为 false 只留还有未复核天数的人，为 true 只留已全部复核的人，为 null 不筛。
    /// <paramref name="sorting"/> 只认 unreviewedDays、issueDays、employeeName、departmentName（可带 desc），其余回落到默认序；
    /// 考勤组名不在其中，它要按整段覆盖天数解析，排序在应用层做。
    /// </summary>
    Task<List<EmployeeIssueSummary>> GetIssueSummariesAsync(IssueQuery query, bool? reviewed, string? sorting, int skipCount, int maxResultCount, CancellationToken cancellationToken = default);
    /// <summary>有异常日的员工数（去重），筛选口径与 <see cref="GetIssueSummariesAsync"/> 一致。</summary>
    Task<long> GetIssueEmployeeCountAsync(IssueQuery query, bool? reviewed, CancellationToken cancellationToken = default);
    /// <summary>命中集合里的全部员工 id，筛选口径与 <see cref="GetIssueSummariesAsync"/> 一致；按数据库算不出的口径排序时要先拿到整个集合。</summary>
    Task<List<Guid>> GetIssueEmployeeIdsAsync(IssueQuery query, bool? reviewed, CancellationToken cancellationToken = default);
    /// <summary>按异常类型统计涉及的员工数（去重），每个类型都有键。一人可能命中多类，各值之和可能大于异常人数。</summary>
    Task<Dictionary<AttendanceIssueFlags, int>> GetIssueTypeEmployeeCountsAsync(IssueQuery query, CancellationToken cancellationToken = default);
    /// <summary>区间内的工作日、有异常的日、有单据时长的日，一人一天一行，只取异常分析要的几个数；<paramref name="issuesOnly"/> 只取有异常的日；<paramref name="employeeIds"/> 为 null 不限人。</summary>
    Task<List<IssueAnalysisDay>> GetIssueAnalysisDaysAsync(DateOnly from, DateOnly to, bool issuesOnly, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default);
    /// <summary>区间内缺卡的段。</summary>
    Task<List<IssueMissingPunch>> GetIssueMissingPunchesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>区间内至少有一段缺卡、或整段没打卡被记旷工的日子，带这天的全部段；批量补卡判缺哪几张卡用。</summary>
    Task<List<MakeupDaySource>> GetMakeupCandidateDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>区间内生效值旷工分钟大于 0 的日子；批量豁免旷工用。</summary>
    Task<List<AbsentDaySource>> GetAbsentDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>区间内 Kind = ScheduledWorkday 的日数（全员）。</summary>
    Task<int> CountAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>系统加班大于 0 的天；<paramref name="employeeIds"/> 为空即不限员工。只取这三个值，加班核对列表不必把整月日结果读进来。</summary>
    Task<List<DayOvertime>> GetOvertimeDaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, CancellationToken cancellationToken = default);
    /// <summary>区间内有日结果的员工，含已离职者：他们的旧结果要能被重算访问到才清得掉。</summary>
    Task<List<Guid>> GetEmployeeIdsWithDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>按考勤组或班次数出会被重算改写的已核算日；<paramref name="closed"/> 覆盖到的日子排除在外——
    /// 封账日重算时本就跳过，算进去是虚报。两个 id 必须恰好给一个。<paramref name="from"/> / <paramref name="to"/> 限定日期区间，为空不限。</summary>
    Task<CalculationImpact> GetCalculationImpactAsync(Guid? attendanceGroupId, Guid? shiftId, IReadOnlyList<ClosedRange> closed, DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default);
    /// <summary>落在 <paramref name="dates"/> 上、属于 <paramref name="attendanceGroupIds"/> 的已核算日，封账日排除口径同上；组或日期为空时为空。</summary>
    Task<CalculationImpact> GetCalculationImpactAsync(IReadOnlyCollection<Guid> attendanceGroupIds, IReadOnlyCollection<DateOnly> dates, IReadOnlyList<ClosedRange> closed, CancellationToken cancellationToken = default);
    /// <summary>已核算日里 RawMinutes != EffectiveMinutes 或请假时刻零碎（FragmentedTime）的申请，<paramref name="category"/> 不为 null 时只取折算或只取零碎，在计数与分页前生效；按员工、日期、行 Id 排序；<paramref name="employeeIds"/> 为 null 不限员工，空集合为空。</summary>
    Task<List<AppliedLeaveRow>> GetAppliedLeavesAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken = default);
    Task<List<AdjustedAppliedRequestRow>> GetAdjustedAppliedRequestsAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, AdjustedRequestCategory? category, int skip, int take, CancellationToken cancellationToken = default);
    Task<long> GetAdjustedAppliedRequestCountAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, AdjustedRequestCategory? category, CancellationToken cancellationToken = default);
    /// <summary>与 <see cref="GetAdjustedAppliedRequestCountAsync"/> 同一筛选，按员工去重计数。</summary>
    Task<long> GetAdjustedAppliedRequestEmployeeCountAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, AdjustedRequestCategory? category, CancellationToken cancellationToken = default);
}
