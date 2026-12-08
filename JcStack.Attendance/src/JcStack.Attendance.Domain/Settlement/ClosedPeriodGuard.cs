using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>封账周期查询：直接查库，不做实例内缓存——每个消费方各自持有一个 Transient 实例，缓存无法跨消费方共享，封账/重开后也不会失效。</summary>
public class ClosedPeriodGuard : DomainService, IClosedPeriodGuard, ITransientDependency
{
    private readonly IAttendancePeriodRepository _periods;
    public ClosedPeriodGuard(IAttendancePeriodRepository periods) => _periods = periods;

    public virtual async Task<IReadOnlyList<ClosedRange>> GetClosedRangesAsync(DateOnly from, DateOnly to)
        => await _periods.GetClosedRangesAsync(from, to);

    public virtual async Task ThrowIfIntersectsAsync(DateOnly from, DateOnly to)
    {
        var hit = (await GetClosedRangesAsync(from, to)).FirstIntersecting(from, to);
        if (hit != null) throw new BusinessException(AttendanceErrorCodes.PeriodClosed).WithData("Code", hit.Code);
    }
}
