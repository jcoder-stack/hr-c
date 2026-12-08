using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Correction.BulkExcuse;
using JcStack.Attendance.Correction.BulkMakeup;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

public class EfCoreAttendanceDayRepository : EfCoreRepository<IAttendanceDbContext, AttendanceDay, Guid>, IAttendanceDayRepository
{
    private static readonly AttendanceIssueFlags[] ReportedIssueTypes =
    {
        AttendanceIssueFlags.Absent, AttendanceIssueFlags.Late, AttendanceIssueFlags.EarlyLeave,
        AttendanceIssueFlags.MissingCheckIn, AttendanceIssueFlags.MissingCheckOut, AttendanceIssueFlags.ShiftMismatch
    };

    // 白名单里只能是纯属性：ABP 的动态排序守卫会挡下 OrderBy 里的表达式，所以空名字折成 "" 的事放在投影里做。
    // 名字为空的人必须落在固定一端——null 在 Postgres 升序落尾、降序落头，两个方向位置不一致会让 HR 以为漏了人。
    private static readonly IReadOnlyDictionary<string, string> IssueSortFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["date"] = "Day.Date",
        ["employeeName"] = nameof(IssueOwnerRow.EmployeeName),
        ["departmentName"] = nameof(IssueOwnerRow.DepartmentName),
        ["attendanceGroupName"] = nameof(IssueOwnerRow.AttendanceGroupName)
    };

    private static readonly IReadOnlyDictionary<string, string> SummarySortFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["unreviewedDays"] = nameof(SummaryRow.UnreviewedDays),
        ["issueDays"] = nameof(SummaryRow.IssueDays),
        ["employeeName"] = nameof(SummaryRow.EmployeeName),
        ["departmentName"] = nameof(SummaryRow.DepartmentName)
    };

    private static readonly string DefaultSummarySort = $"{nameof(SummaryRow.UnreviewedDays)} desc, {nameof(SummaryRow.IssueDays)} desc";

    public EfCoreAttendanceDayRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public override async Task<IQueryable<AttendanceDay>> WithDetailsAsync()
        => (await GetQueryableAsync()).Include(x => x.Segments).Include(x => x.AppliedRequests).Include(x => x.Warnings).AsSplitQuery();

    public virtual async Task<AttendanceDay?> FindAsync(Guid employeeId, DateOnly date, CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync()).FirstOrDefaultAsync(x => x.EmployeeId == employeeId && x.Date == date, GetCancellationToken(cancellationToken));

    public virtual async Task<List<AttendanceDay>> GetListAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync()).Where(x => x.EmployeeId == employeeId && x.Date >= from && x.Date <= to).OrderBy(x => x.Date).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<AttendanceDay>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new List<AttendanceDay>();
        return await (await WithDetailsAsync()).Where(x => ids.Contains(x.EmployeeId) && x.Date >= from && x.Date <= to)
            .OrderBy(x => x.EmployeeId).ThenBy(x => x.Date).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<(Guid EmployeeId, DateOnly Date)>> GetShiftMismatchDaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, CancellationToken cancellationToken = default)
    {
        if (employeeIds is { Count: 0 }) return new List<(Guid, DateOnly)>();
        var ids = employeeIds?.ToList();
        var rows = await (await GetQueryableAsync())
            .Where(d => d.Date >= from && d.Date <= to && (d.Figures.IssueFlags & AttendanceIssueFlags.ShiftMismatch) != AttendanceIssueFlags.None)
            .WhereIf(ids != null, d => ids!.Contains(d.EmployeeId))
            .OrderBy(d => d.EmployeeId).ThenBy(d => d.Date)
            .Select(d => new { d.EmployeeId, d.Date })
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Select(r => (r.EmployeeId, r.Date)).ToList();
    }

    public virtual async Task<List<AppliedLeaveRow>> GetAppliedLeavesAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken = default)
    {
        if (requestIds.Count == 0) return new List<AppliedLeaveRow>();
        var ids = requestIds.ToList();
        return await (await GetQueryableAsync())
            .Where(d => d.Date >= from && d.Date <= to)
            .SelectMany(d => d.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave && ids.Contains(a.RequestId)),
                (d, a) => new AppliedLeaveRow(d.EmployeeId, d.Date, a.RequestId, a.EffectiveMinutes, a.StatedPreferred, a.SystemMinutes, d.Figures.ScheduledMinutes))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<AdjustedAppliedRequestRow>> GetAdjustedAppliedRequestsAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, AdjustedRequestCategory? category, int skip, int take, CancellationToken cancellationToken = default)
    {
        if (employeeIds is { Count: 0 }) return new List<AdjustedAppliedRequestRow>();
        // 自有集合行的 Id 是影子主键，同一天同一张单出现多行时靠它排出稳定的页
        return await (await AdjustedRowsAsync(from, to, employeeIds, category))
            .OrderBy(x => x.Day.EmployeeId).ThenBy(x => x.Day.Date).ThenBy(x => EF.Property<int>(x.Applied, "Id"))
            .Skip(skip).Take(take)
            .Select(x => new AdjustedAppliedRequestRow(x.Day.EmployeeId, x.Day.Date, x.Applied.Kind, x.Applied.RequestId, x.Applied.LeaveType, x.Applied.RawMinutes, x.Applied.EffectiveMinutes, x.Applied.ChainMinutes, x.Applied.FragmentedTime, x.Applied.StatedPreferred, x.Applied.OutsideShiftMinutes))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<long> GetAdjustedAppliedRequestCountAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, AdjustedRequestCategory? category, CancellationToken cancellationToken = default)
        => employeeIds is { Count: 0 } ? 0 : await (await AdjustedRowsAsync(from, to, employeeIds, category)).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetAdjustedAppliedRequestEmployeeCountAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, AdjustedRequestCategory? category, CancellationToken cancellationToken = default)
        => employeeIds is { Count: 0 } ? 0 : await (await AdjustedRowsAsync(from, to, employeeIds, category)).Select(x => x.Day.EmployeeId).Distinct().LongCountAsync(GetCancellationToken(cancellationToken));

    private async Task<IQueryable<AdjustedRow>> AdjustedRowsAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, AdjustedRequestCategory? category)
    {
        var ids = employeeIds?.ToList();
        Expression<Func<AppliedRequest, bool>> filter = category switch
        {
            AdjustedRequestCategory.Adjusted => a => a.RawMinutes != a.EffectiveMinutes && !a.StatedPreferred,
            AdjustedRequestCategory.Fragmented => a => a.FragmentedTime,
            _ => a => (a.RawMinutes != a.EffectiveMinutes && !a.StatedPreferred) || a.FragmentedTime
        };
        return (await GetQueryableAsync())
            .Where(d => d.Date >= from && d.Date <= to)
            .WhereIf(ids != null, d => ids!.Contains(d.EmployeeId))
            .SelectMany(d => d.AppliedRequests.AsQueryable().Where(filter), (d, a) => new AdjustedRow { Day = d, Applied = a });
    }

    public virtual async Task<List<IssueDayRow>> GetIssuesAsync(IssueQuery query, bool? reviewed, string? sorting, int skipCount, int maxResultCount, CancellationToken cancellationToken = default)
    {
        var rows = await (await OwnedIssueRowsAsync(query, reviewed))
            .OrderBy(SortingNormalizer.Normalize(sorting, IssueSortFields, "Day.Date"))
            .ThenBy(x => x.Day.EmployeeId)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Select(r => new IssueDayRow(r.Day, r.Reviewed, IssueDayQueries.KindOf(r.Corrected, r.Confirmed), NullIfEmpty(r.DepartmentName), NullIfEmpty(r.AttendanceGroupName))).ToList();
    }

    public virtual async Task<long> GetIssueCountAsync(IssueQuery query, bool? reviewed, CancellationToken cancellationToken = default)
        => reviewed.HasValue
            ? await ReviewedOnly(await IssueRowsAsync(query), reviewed).LongCountAsync(GetCancellationToken(cancellationToken))
            : await Filtered(await GetQueryableAsync(), query).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<EmployeeIssueSummary>> GetIssueSummariesAsync(IssueQuery query, bool? reviewed, string? sorting, int skipCount, int maxResultCount, CancellationToken cancellationToken = default)
    {
        var rows = await (await OwnedSummaryRowsAsync(query, reviewed))
            .OrderBy(SortingNormalizer.Normalize(sorting, SummarySortFields, DefaultSummarySort))
            .ThenBy(x => x.EmployeeId)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Select(r => new EmployeeIssueSummary(r.EmployeeId, r.IssueDays, r.ReviewedDays, r.ConfirmedDays, r.AbsentDays, r.LateDays, r.EarlyLeaveDays, r.MissingCheckInDays, r.MissingCheckOutDays, r.ShiftMismatchDays,
            r.AbsentMinutes, r.LateMinutes, r.EarlyLeaveMinutes)).ToList();
    }

    public virtual async Task<long> GetIssueEmployeeCountAsync(IssueQuery query, bool? reviewed, CancellationToken cancellationToken = default)
        => await (await SummaryRowsAsync(query, reviewed)).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<Guid>> GetIssueEmployeeIdsAsync(IssueQuery query, bool? reviewed, CancellationToken cancellationToken = default)
        => await (await SummaryRowsAsync(query, reviewed)).Select(x => x.EmployeeId).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<Dictionary<AttendanceIssueFlags, int>> GetIssueTypeEmployeeCountsAsync(IssueQuery query, CancellationToken cancellationToken = default)
    {
        // 数据库先按（员工, 标志位组合）去重，每人只剩几种组合，回到内存再按位拆开数人
        var combinations = await Filtered(await GetQueryableAsync(), query)
            .Select(x => new { x.EmployeeId, Flags = x.Figures.IssueFlags })
            .Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));
        return ReportedIssueTypes.ToDictionary(type => type,
            type => combinations.Where(c => (c.Flags & type) != AttendanceIssueFlags.None).Select(c => c.EmployeeId).Distinct().Count());
    }

    public virtual async Task<List<IssueAnalysisDay>> GetIssueAnalysisDaysAsync(DateOnly from, DateOnly to, bool issuesOnly, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .WhereIf(issuesOnly, x => x.Figures.IssueFlags != AttendanceIssueFlags.None)
            .WhereIf(!issuesOnly, x => x.Kind == DayKind.ScheduledWorkday || x.Figures.IssueFlags != AttendanceIssueFlags.None
                || x.Figures.LeaveMinutes > 0 || x.Figures.OutingMinutes > 0 || x.Figures.BusinessTripMinutes > 0)
            .OrderBy(x => x.Date).ThenBy(x => x.EmployeeId)
            .Select(x => new IssueAnalysisDay(x.EmployeeId, x.Date, x.AttendanceGroupId, x.ShiftId, x.Kind, x.SettlementMode, x.Figures.IssueFlags,
                x.Figures.LateMinutes, x.Figures.EarlyLeaveMinutes, x.Figures.AbsentMinutes, x.Figures.PunchCount,
                x.Figures.LeaveMinutes > 0 || x.Figures.OutingMinutes > 0 || x.Figures.BusinessTripMinutes > 0))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<IssueMissingPunch>> GetIssueMissingPunchesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(d => d.Date >= from && d.Date <= to)
            .SelectMany(d => d.Segments.Where(s => (s.Flags & (AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut)) != AttendanceIssueFlags.None),
                (d, s) => new IssueMissingPunch(d.EmployeeId, d.Date, s.Index, s.Flags))
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<MakeupDaySource>> GetMakeupCandidateDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        const AttendanceIssueFlags missing = AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut;
        var rows = await (await GetQueryableAsync())
            .Where(d => d.Date >= from && d.Date <= to
                        && d.Segments.Any(s => (s.Flags & missing) != AttendanceIssueFlags.None || (s.CheckInUtc == null && s.CheckOutUtc == null && s.AbsentMinutes > 0)))
            .SelectMany(d => d.Segments, (d, s) => new
            {
                d.Id, d.EmployeeId, d.Date, d.AttendanceGroupId, d.ShiftId, d.Figures.PunchCount,
                s.Index, s.PlannedStartUtc, s.PlannedEndUtc, s.CheckInUtc, s.CheckOutUtc, s.AbsentMinutes, s.Flags
            })
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.GroupBy(r => r.Id)
            .Select(g => new MakeupDaySource(g.First().EmployeeId, g.First().Date, g.First().AttendanceGroupId, g.First().ShiftId, g.First().PunchCount,
                g.Select(s => new MakeupSegmentSource(s.Index, s.PlannedStartUtc, s.PlannedEndUtc, s.CheckInUtc, s.CheckOutUtc, s.AbsentMinutes, s.Flags)).ToList()))
            .ToList();
    }

    public virtual async Task<List<AbsentDaySource>> GetAbsentDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var rows = await (await GetQueryableAsync())
            .Where(d => d.Date >= from && d.Date <= to && d.Figures.AbsentMinutes > 0)
            .Select(d => new
            {
                d.EmployeeId, d.Date, d.AttendanceGroupId, d.ShiftId,
                d.Figures.TotalWorkMinutes, d.Figures.LeaveMinutes, d.Figures.OutingMinutes, d.Figures.BusinessTripMinutes, d.Figures.LateMinutes,
                d.Figures.EarlyLeaveMinutes, d.Figures.AbsentMinutes, d.Figures.ScheduledMinutes, d.Figures.PunchCount, d.Figures.IssueFlags, d.Figures.OvertimeMinutes
            })
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Select(r => new AbsentDaySource(r.EmployeeId, r.Date, r.AttendanceGroupId, r.ShiftId,
            new DayFigures(r.TotalWorkMinutes, r.LeaveMinutes, r.OutingMinutes, r.BusinessTripMinutes, r.LateMinutes, r.EarlyLeaveMinutes, r.AbsentMinutes,
                r.ScheduledMinutes, r.PunchCount, r.IssueFlags, r.OvertimeMinutes))).ToList();
    }

    public virtual async Task<int> CountAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).CountAsync(x => x.Date >= from && x.Date <= to && x.Kind == DayKind.ScheduledWorkday, GetCancellationToken(cancellationToken));

    public virtual async Task<List<DayOvertime>> GetOvertimeDaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to && x.Figures.OvertimeMinutes > 0)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .Select(x => new DayOvertime(x.EmployeeId, x.Date, x.Figures.OvertimeMinutes))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Guid>> GetEmployeeIdsWithDaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.Date >= from && x.Date <= to).Select(x => x.EmployeeId).Distinct().ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<CalculationImpact> GetCalculationImpactAsync(Guid? attendanceGroupId, Guid? shiftId, IReadOnlyList<ClosedRange> closed, DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default)
    {
        if (attendanceGroupId.HasValue == shiftId.HasValue)
            throw new ArgumentException("Exactly one of attendanceGroupId / shiftId must be given.");

        var query = (await GetQueryableAsync())
            .WhereIf(attendanceGroupId.HasValue, x => x.AttendanceGroupId == attendanceGroupId!.Value)
            .WhereIf(shiftId.HasValue, x => x.ShiftId == shiftId!.Value)
            .WhereIf(from.HasValue, x => x.Date >= from!.Value)
            .WhereIf(to.HasValue, x => x.Date <= to!.Value);

        return await ImpactOfAsync(query, closed, cancellationToken);
    }

    public virtual async Task<CalculationImpact> GetCalculationImpactAsync(IReadOnlyCollection<Guid> attendanceGroupIds, IReadOnlyCollection<DateOnly> dates, IReadOnlyList<ClosedRange> closed, CancellationToken cancellationToken = default)
    {
        if (attendanceGroupIds.Count == 0 || dates.Count == 0) return CalculationImpact.None;

        var groupIds = attendanceGroupIds.ToList();
        var dateList = dates.ToList();
        var query = (await GetQueryableAsync())
            .Where(x => x.AttendanceGroupId.HasValue && groupIds.Contains(x.AttendanceGroupId.Value) && dateList.Contains(x.Date));
        return await ImpactOfAsync(query, closed, cancellationToken);
    }

    private async Task<CalculationImpact> ImpactOfAsync(IQueryable<AttendanceDay> query, IReadOnlyList<ClosedRange> closed, CancellationToken cancellationToken)
    {
        // 封账区间条数是个位数（按周期算），逐段排除比把区间表带进查询简单，也不必为它建临时表
        foreach (var range in closed)
            query = query.Where(x => x.Date < range.From || x.Date > range.To);

        var rows = await query.Select(x => new { x.EmployeeId, x.Date }).ToListAsync(GetCancellationToken(cancellationToken));
        if (rows.Count == 0) return CalculationImpact.None;

        return new CalculationImpact(
            rows.Count,
            rows.Select(x => x.EmployeeId).Distinct().Count(),
            rows.Min(x => x.Date),
            rows.Max(x => x.Date),
            rows.Select(x => x.EmployeeId).Distinct().ToList());
    }

    private async Task<IQueryable<ReviewedIssueDay>> IssueRowsAsync(IssueQuery query)
        => IssueDayQueries.WithReviewed(Filtered(await GetQueryableAsync(), query), (await GetDbContextAsync()).Corrections);

    private static IQueryable<ReviewedIssueDay> ReviewedOnly(IQueryable<ReviewedIssueDay> rows, bool? reviewed)
        => reviewed.HasValue ? rows.Where(x => x.Reviewed == reviewed.Value) : rows;

    private async Task<IQueryable<SummaryRow>> SummaryRowsAsync(IssueQuery query, bool? reviewed)
    {
        var grouped = (await IssueRowsAsync(query))
            .GroupBy(x => x.Day.EmployeeId)
            .Select(g => new SummaryRow
            {
                EmployeeId = g.Key,
                IssueDays = g.Count(),
                ReviewedDays = g.Count(x => x.Reviewed),
                ConfirmedDays = g.Count(x => x.Confirmed && !x.Corrected),
                UnreviewedDays = g.Count() - g.Count(x => x.Reviewed),
                AbsentDays = g.Count(x => (x.Day.Figures.IssueFlags & AttendanceIssueFlags.Absent) != AttendanceIssueFlags.None),
                LateDays = g.Count(x => (x.Day.Figures.IssueFlags & AttendanceIssueFlags.Late) != AttendanceIssueFlags.None),
                EarlyLeaveDays = g.Count(x => (x.Day.Figures.IssueFlags & AttendanceIssueFlags.EarlyLeave) != AttendanceIssueFlags.None),
                MissingCheckInDays = g.Count(x => (x.Day.Figures.IssueFlags & AttendanceIssueFlags.MissingCheckIn) != AttendanceIssueFlags.None),
                MissingCheckOutDays = g.Count(x => (x.Day.Figures.IssueFlags & AttendanceIssueFlags.MissingCheckOut) != AttendanceIssueFlags.None),
                ShiftMismatchDays = g.Count(x => (x.Day.Figures.IssueFlags & AttendanceIssueFlags.ShiftMismatch) != AttendanceIssueFlags.None),
                AbsentMinutes = g.Sum(x => x.Day.Figures.AbsentMinutes),
                LateMinutes = g.Sum(x => x.Day.Figures.LateMinutes),
                EarlyLeaveMinutes = g.Sum(x => x.Day.Figures.EarlyLeaveMinutes)
            });
        return reviewed switch
        {
            true => grouped.Where(x => x.ReviewedDays == x.IssueDays),
            false => grouped.Where(x => x.ReviewedDays < x.IssueDays),
            _ => grouped
        };
    }

    /// <summary>异常日带上归属：部门名取该员工排在最前的部门（企微导出顺序，Order == 0）在 Department 主数据上的名字——
    /// 完整的多部门拼接文本只在展示层现算，这里只是排序键；组名取该日行自带的 AttendanceGroupId。</summary>
    private async Task<IQueryable<IssueOwnerRow>> OwnedIssueRowsAsync(IssueQuery query, bool? reviewed)
    {
        var db = await GetDbContextAsync();
        var employeeDepartments = db.Set<EmployeeDepartment>();
        var departments = db.Departments;
        var groups = db.AttendanceGroups;
        return ReviewedOnly(await IssueRowsAsync(query), reviewed).Select(r => new IssueOwnerRow
        {
            Day = r.Day,
            Reviewed = r.Reviewed,
            Corrected = r.Corrected,
            Confirmed = r.Confirmed,
            EmployeeName = db.Employees.Where(e => e.Id == r.Day.EmployeeId).Select(e => e.Name).FirstOrDefault() ?? string.Empty,
            DepartmentName = departments.Where(d => employeeDepartments.Any(ed => ed.EmployeeId == r.Day.EmployeeId && ed.Order == 0 && ed.DepartmentId == d.Id)).Select(d => d.Name).FirstOrDefault() ?? string.Empty,
            AttendanceGroupName = groups.Where(g => g.Id == r.Day.AttendanceGroupId).Select(g => g.Name).FirstOrDefault() ?? string.Empty
        });
    }

    /// <summary>聚合行补上排序要用的员工名与第一部门名（Order == 0）；左连接而非内连接，员工或部门主数据缺失的人不能从清单里消失。</summary>
    private async Task<IQueryable<SummaryRow>> OwnedSummaryRowsAsync(IssueQuery query, bool? reviewed)
    {
        var db = await GetDbContextAsync();
        var grouped = await SummaryRowsAsync(query, reviewed);
        var firstDepartments = db.Set<EmployeeDepartment>().Where(ed => ed.Order == 0);
        return from r in grouped
               join e in db.Employees on r.EmployeeId equals e.Id into es
               from e in es.DefaultIfEmpty()
               join ed in firstDepartments on r.EmployeeId equals ed.EmployeeId into eds
               from ed in eds.DefaultIfEmpty()
               join d in db.Departments on ed.DepartmentId equals (Guid?)d.Id into ds
               from d in ds.DefaultIfEmpty()
               select new SummaryRow
               {
                   EmployeeId = r.EmployeeId,
                   EmployeeName = e.Name ?? string.Empty,
                   DepartmentName = d.Name ?? string.Empty,
                   IssueDays = r.IssueDays,
                   ReviewedDays = r.ReviewedDays,
                   ConfirmedDays = r.ConfirmedDays,
                   UnreviewedDays = r.UnreviewedDays,
                   AbsentDays = r.AbsentDays,
                   LateDays = r.LateDays,
                   EarlyLeaveDays = r.EarlyLeaveDays,
                   MissingCheckInDays = r.MissingCheckInDays,
                   MissingCheckOutDays = r.MissingCheckOutDays,
                   ShiftMismatchDays = r.ShiftMismatchDays,
                   AbsentMinutes = r.AbsentMinutes,
                   LateMinutes = r.LateMinutes,
                   EarlyLeaveMinutes = r.EarlyLeaveMinutes
               };
    }

    private static IQueryable<AttendanceDay> Filtered(IQueryable<AttendanceDay> q, IssueQuery query)
    {
        var ids = query.EmployeeIds?.ToList();
        var groupIds = query.AttendanceGroupIds?.ToList();
        var types = query.IssueTypes;
        return q.Where(x => x.Date >= query.From && x.Date <= query.To && x.Figures.IssueFlags != AttendanceIssueFlags.None)
            .WhereIf(groupIds != null, x => x.AttendanceGroupId.HasValue && groupIds!.Contains(x.AttendanceGroupId.Value))
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .WhereIf(types.HasValue && types.Value != AttendanceIssueFlags.None, x => (x.Figures.IssueFlags & types!.Value) != AttendanceIssueFlags.None);
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private sealed class AdjustedRow
    {
        public AttendanceDay Day { get; set; } = null!;
        public AppliedRequest Applied { get; set; } = null!;
    }

    private sealed class IssueOwnerRow
    {
        public AttendanceDay Day { get; set; } = null!;
        public bool Reviewed { get; set; }
        public bool Corrected { get; set; }
        public bool Confirmed { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string DepartmentName { get; set; } = string.Empty;
        public string AttendanceGroupName { get; set; } = string.Empty;
    }

    private sealed class SummaryRow
    {
        public Guid EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string DepartmentName { get; set; } = string.Empty;
        public int IssueDays { get; set; }
        public int ReviewedDays { get; set; }
        public int ConfirmedDays { get; set; }
        public int UnreviewedDays { get; set; }
        public int AbsentDays { get; set; }
        public int LateDays { get; set; }
        public int EarlyLeaveDays { get; set; }
        public int MissingCheckInDays { get; set; }
        public int MissingCheckOutDays { get; set; }
        public int ShiftMismatchDays { get; set; }
        public int AbsentMinutes { get; set; }
        public int LateMinutes { get; set; }
        public int EarlyLeaveMinutes { get; set; }
    }
}
