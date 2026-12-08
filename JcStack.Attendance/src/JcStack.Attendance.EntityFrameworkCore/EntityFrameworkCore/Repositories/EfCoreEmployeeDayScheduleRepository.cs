using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Periods;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class EfCoreEmployeeDayScheduleRepository : EfCoreRepository<IAttendanceDbContext, EmployeeDaySchedule, Guid>, IEmployeeDayScheduleRepository
{
    public EfCoreEmployeeDayScheduleRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    /// <summary>ABP 默认实现每次都枚举 <c>DbSet.Local</c> 判断实体是否已跟踪，枚举会先对全部已跟踪实体做一遍 DetectChanges；
    /// 排班生成在一个工作单元里跟踪整期上万行再逐行更新，整体退化成平方级。这里只检测这一个实体。</summary>
    public override async Task<EmployeeDaySchedule> UpdateAsync(EmployeeDaySchedule entity, bool autoSave = false, CancellationToken cancellationToken = default)
    {
        var dbSet = await GetDbSetAsync();
        if (dbSet.Entry(entity).State == EntityState.Detached) dbSet.Update(entity);
        if (autoSave) await SaveChangesAsync(GetCancellationToken(cancellationToken));
        return entity;
    }

    public virtual async Task<List<EmployeeDaySchedule>> GetListAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(x => x.EmployeeId == employeeId && x.Date >= from && x.Date <= to)
            .OrderBy(x => x.Date)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeDaySchedule>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        var query = await GetQueryableAsync();
        return await query
            .Where(x => ids.Contains(x.EmployeeId) && x.Date >= from && x.Date <= to)
            .OrderBy(x => x.Date)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeDaySchedule>> GetListByGroupAsync(Guid attendanceGroupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(x => x.AttendanceGroupId == attendanceGroupId && x.Date >= from && x.Date <= to)
            .OrderBy(x => x.Date)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> DeleteRangeAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(x => x.EmployeeId == employeeId && x.Date >= from && x.Date <= to)
            .ExecuteDeleteAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<DateOnly?> GetMinDateAsync(CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.AnyAsync(GetCancellationToken(cancellationToken)) ? await query.MinAsync(x => x.Date, GetCancellationToken(cancellationToken)) : null;
    }

    public virtual async Task<DateOnly?> GetMaxScheduledDateAsync(IEnumerable<Guid> employeeIds, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Distinct().ToList();
        if (ids.Count == 0) return null;

        var query = await GetQueryableAsync();
        var matching = query.Where(x => ids.Contains(x.EmployeeId));
        return await matching.AnyAsync(GetCancellationToken(cancellationToken))
            ? await matching.MaxAsync(x => x.Date, GetCancellationToken(cancellationToken))
            : null;
    }

    public virtual async Task<List<EmployeeScheduleCoverage>> GetCoverageAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Distinct().ToList();
        if (ids.Count == 0) return new List<EmployeeScheduleCoverage>();

        var query = await GetQueryableAsync();
        return await query
            .Where(x => ids.Contains(x.EmployeeId) && x.Date >= from && x.Date <= to)
            .GroupBy(x => x.EmployeeId)
            .Select(g => new EmployeeScheduleCoverage(g.Key, g.Min(x => x.Date), g.Max(x => x.Date), g.Count()))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Guid>> GetEmployeeIdsWithScheduleAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .Select(x => x.EmployeeId).Distinct().ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<(Guid EmployeeId, DateOnly Date, ScheduleDecidedBy DecidedBy)>> GetDecidedByAsync(DateOnly from, DateOnly to, IReadOnlyCollection<ScheduleDecidedBy> sources, CancellationToken cancellationToken = default)
    {
        var wanted = sources.ToList();
        var rows = await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to && wanted.Contains(x.DecidedBy))
            .Select(x => new { x.EmployeeId, x.Date, x.DecidedBy })
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Select(x => (x.EmployeeId, x.Date, x.DecidedBy)).ToList();
    }

    public virtual async Task<int> CountWorkdaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? excludeGroupIds = null, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to && x.Kind == DayKind.ScheduledWorkday)
            .WhereIf(excludeGroupIds is { Count: > 0 }, x => x.AttendanceGroupId == null || !excludeGroupIds!.Contains(x.AttendanceGroupId.Value))
            .CountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<int> CountWorkdaysWithoutDayAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? excludeGroupIds = null, CancellationToken cancellationToken = default)
    {
        var db = await GetDbContextAsync();
        return await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to && x.Kind == DayKind.ScheduledWorkday)
            .WhereIf(excludeGroupIds is { Count: > 0 }, x => x.AttendanceGroupId == null || !excludeGroupIds!.Contains(x.AttendanceGroupId.Value))
            .Where(x => !db.AttendanceDays.Any(d => d.EmployeeId == x.EmployeeId && d.Date == x.Date))
            .CountAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> CountScheduledEmployeesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to && x.Kind == DayKind.ScheduledWorkday)
            .Select(x => x.EmployeeId).Distinct()
            .CountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<int> CountByShiftAsync(Guid shiftId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default)
    {
        var query = (await GetQueryableAsync()).Where(x => x.ShiftId == shiftId);
        foreach (var range in excluding)
            query = query.Where(x => x.Date < range.From || x.Date > range.To);
        return await query.CountAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default)
    {
        var query = (await GetQueryableAsync()).Where(x => x.AttendanceGroupId == groupId);
        foreach (var range in excluding)
            query = query.Where(x => x.Date < range.From || x.Date > range.To);
        return await query.CountAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<bool> AnyByGroupWithinAsync(Guid groupId, IReadOnlyList<ClosedRange> within, CancellationToken cancellationToken = default)
        => await AnyWithinAsync((await GetQueryableAsync()).Where(x => x.AttendanceGroupId == groupId), within, cancellationToken);

    public virtual async Task<bool> AnyByShiftWithinAsync(Guid shiftId, IReadOnlyList<ClosedRange> within, CancellationToken cancellationToken = default)
        => await AnyWithinAsync((await GetQueryableAsync()).Where(x => x.ShiftId == shiftId), within, cancellationToken);

    private async Task<bool> AnyWithinAsync(IQueryable<EmployeeDaySchedule> query, IReadOnlyList<ClosedRange> within, CancellationToken cancellationToken)
    {
        foreach (var range in within)
            if (await query.AnyAsync(x => x.Date >= range.From && x.Date <= range.To, GetCancellationToken(cancellationToken)))
                return true;
        return false;
    }
}
