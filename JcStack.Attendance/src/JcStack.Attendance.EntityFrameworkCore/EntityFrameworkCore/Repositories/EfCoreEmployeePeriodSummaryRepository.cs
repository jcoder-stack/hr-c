using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class EfCoreEmployeePeriodSummaryRepository : EfCoreRepository<IAttendanceDbContext, EmployeePeriodSummary, Guid>, IEmployeePeriodSummaryRepository
{
    private static readonly IReadOnlyDictionary<string, string> SortFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(SummaryFigures.IssueDays)] = $"{nameof(EmployeePeriodSummary.Figures)}.{nameof(SummaryFigures.IssueDays)}",
        [nameof(SummaryFigures.ShiftMismatchPendingDays)] = $"{nameof(EmployeePeriodSummary.Figures)}.{nameof(SummaryFigures.ShiftMismatchPendingDays)}",
        [nameof(SummaryFigures.AbsentDays)] = $"{nameof(EmployeePeriodSummary.Figures)}.{nameof(SummaryFigures.AbsentDays)}",
        [nameof(SummaryFigures.LateCount)] = $"{nameof(EmployeePeriodSummary.Figures)}.{nameof(SummaryFigures.LateCount)}",
        [nameof(SummaryFigures.EarlyLeaveCount)] = $"{nameof(EmployeePeriodSummary.Figures)}.{nameof(SummaryFigures.EarlyLeaveCount)}",
        [nameof(SummaryFigures.ActualWorkDays)] = $"{nameof(EmployeePeriodSummary.Figures)}.{nameof(SummaryFigures.ActualWorkDays)}",
        [nameof(EmployeePeriodSummary.EmployeeId)] = nameof(EmployeePeriodSummary.EmployeeId),
        [nameof(EmployeePeriodSummary.DepartmentName)] = nameof(EmployeePeriodSummary.DepartmentName),
        [nameof(EmployeePeriodSummary.AttendanceGroupName)] = nameof(EmployeePeriodSummary.AttendanceGroupName)
    };

    public EfCoreEmployeePeriodSummaryRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public override async Task<IQueryable<EmployeePeriodSummary>> WithDetailsAsync()
        => (await GetQueryableAsync()).Include(x => x.LeaveByType);

    public virtual async Task<EmployeePeriodSummary?> FindAsync(Guid periodId, Guid employeeId, CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync()).FirstOrDefaultAsync(x => x.PeriodId == periodId && x.EmployeeId == employeeId, GetCancellationToken(cancellationToken));

    public virtual async Task<List<EmployeePeriodSummary>> GetListByPeriodAsync(Guid periodId, CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync()).Where(x => x.PeriodId == periodId).OrderBy(x => x.EmployeeId).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<EmployeePeriodSummary>> GetPagedListAsync(PeriodSummaryQuery query, string? sorting, int skip, int max, CancellationToken cancellationToken = default)
        => await (await FilteredAsync(await WithDetailsAsync(), query))
            // HR 按部门做核算分析，所以默认按部门；同部门内再按 EmployeeId 兜底，否则分页的边界会漂
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(EmployeePeriodSummary.DepartmentName)))
            .ThenBy(x => x.EmployeeId)
            .Skip(skip).Take(max)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(PeriodSummaryQuery query, CancellationToken cancellationToken = default)
        => await (await FilteredAsync(await GetQueryableAsync(), query)).LongCountAsync(GetCancellationToken(cancellationToken));

    private async Task<IQueryable<EmployeePeriodSummary>> FilteredAsync(IQueryable<EmployeePeriodSummary> q, PeriodSummaryQuery query)
    {
        var ids = query.EmployeeIds?.ToList();
        q = q.Where(x => x.PeriodId == query.PeriodId)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .WhereIf(query.OnlyWithIssues, x => x.Figures.IssueDays > 0);
        if (!query.OnlyUnreviewed) return q;

        // 未复核是逐日的事实，汇总行上没有这个数；回到异常日上按同一处复核定义筛出还剩活的人
        var dbContext = await GetDbContextAsync();
        var issueDays = dbContext.AttendanceDays.Where(d => d.Date >= query.From && d.Date <= query.To && d.Figures.IssueFlags != AttendanceIssueFlags.None);
        var unreviewed = IssueDayQueries.WithReviewed(issueDays, dbContext.Corrections).Where(r => !r.Reviewed).Select(r => r.Day.EmployeeId);
        return q.Where(x => unreviewed.Contains(x.EmployeeId));
    }

    public virtual async Task DeleteByPeriodExceptAsync(Guid periodId, IReadOnlyCollection<Guid> keepEmployeeIds, CancellationToken cancellationToken = default)
    {
        var keep = keepEmployeeIds.ToList();
        var query = await GetQueryableAsync();
        var toRemove = await query.Where(x => x.PeriodId == periodId && !keep.Contains(x.EmployeeId)).ToListAsync(GetCancellationToken(cancellationToken));
        await DeleteManyAsync(toRemove, cancellationToken: cancellationToken);
    }
}
