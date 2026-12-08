using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Schedule;

public interface IEmployeeDayScheduleRepository : IBasicRepository<EmployeeDaySchedule, Guid>
{
    Task<List<EmployeeDaySchedule>> GetListAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<EmployeeDaySchedule>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<EmployeeDaySchedule>> GetListByGroupAsync(Guid attendanceGroupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<int> DeleteRangeAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<DateOnly?> GetMinDateAsync(CancellationToken cancellationToken = default);
    /// <summary>这批人现有排班行里最远伸到哪天——直接对全部行取 MAX，不按员工分组，也不需要显式区间。
    /// 用于清理地平线之外的尾巴：只要有人的排班超出地平线就要把上界抬高，个别人一行都没有（如刚入职还没重排过）不影响其他人的尾巴，因此没有行时返回 null 而不是让整体退化。
    /// 与 <see cref="GetCoverageAsync"/> 刻意不同——那个要显式给定区间、按员工分组返回各自的首末日与行数，用于判定谁的覆盖里有洞；这个只答「最远到哪天」这一个标量。</summary>
    Task<DateOnly?> GetMaxScheduledDateAsync(IEnumerable<Guid> employeeIds, CancellationToken cancellationToken = default);
    /// <summary>区间内每个员工的排班覆盖情况。区间内一行都没有的员工不会出现在结果里，由调用方按「缺口从区间起点算起」处理。
    /// 与 <see cref="GetMaxScheduledDateAsync"/> 刻意不同——那个对全部行取全局 MAX、不分组也不限定区间；这个按员工分组、要求显式区间，用于发现单个员工覆盖区间中间的洞。</summary>
    Task<List<EmployeeScheduleCoverage>> GetCoverageAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<Guid>> GetEmployeeIdsWithScheduleAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default);
    /// <summary>区间内由 <paramref name="sources"/> 定下的排班（员工、日期、来源）。</summary>
    Task<List<(Guid EmployeeId, DateOnly Date, ScheduleDecidedBy DecidedBy)>> GetDecidedByAsync(DateOnly from, DateOnly to, IReadOnlyCollection<ScheduleDecidedBy> sources, CancellationToken cancellationToken = default);
    Task<int> CountWorkdaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? excludeGroupIds = null, CancellationToken cancellationToken = default);
    /// <summary>与 <see cref="CountWorkdaysAsync"/> 同一批行里还没有日结果的那些，即「未核算天数」。
    /// 不能用「排班工作日数减日结果行数」去凑：两边取自不同的表，日结果那边数的是行上的 Kind 快照，
    /// 配置刚改还没重算时它会多出来，减出负数。</summary>
    Task<int> CountWorkdaysWithoutDayAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? excludeGroupIds = null, CancellationToken cancellationToken = default);

    /// <summary>与 <see cref="CountWorkdaysAsync"/> 同一批行，但按员工去重计数。</summary>
    Task<int> CountScheduledEmployeesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>引用该班次的行数；日期落在 <paramref name="excluding"/> 任一区间内的不计。</summary>
    Task<int> CountByShiftAsync(Guid shiftId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default);
    /// <summary>引用该考勤组的行数；日期落在 <paramref name="excluding"/> 任一区间内的不计。</summary>
    Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default);
    /// <summary>日期落在 <paramref name="within"/> 任一区间内、引用该考勤组的行是否存在。</summary>
    Task<bool> AnyByGroupWithinAsync(Guid groupId, IReadOnlyList<ClosedRange> within, CancellationToken cancellationToken = default);
    /// <summary>日期落在 <paramref name="within"/> 任一区间内、引用该班次的行是否存在。</summary>
    Task<bool> AnyByShiftWithinAsync(Guid shiftId, IReadOnlyList<ClosedRange> within, CancellationToken cancellationToken = default);
}
