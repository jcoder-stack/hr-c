using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

public class OffScheduleReviewManager : DomainService
{
    private readonly IOffScheduleReviewRepository _reviews;
    private readonly IClosedPeriodGuard _closedPeriods;

    public OffScheduleReviewManager(IOffScheduleReviewRepository reviews, IClosedPeriodGuard closedPeriods)
    {
        _reviews = reviews;
        _closedPeriods = closedPeriods;
    }

    /// <summary>同一员工同一天只留一条结论：已有记录先删后建，新原因覆盖旧原因。</summary>
    public virtual async Task<OffScheduleReview> MarkAsync(Guid employeeId, DateOnly date, OffScheduleReason reason, string? note, IReadOnlyList<DateTime> punches)
    {
        await _closedPeriods.ThrowIfIntersectsAsync(date, date);
        var review = new OffScheduleReview(GuidGenerator.Create(), CurrentTenant.Id, employeeId, date, reason, note, punches);
        var existing = await _reviews.GetListAsync(employeeId, date);
        // 唯一索引只认未删除行，删除要先落库，否则同一工作单元里的插入可能先于软删除执行而冲突
        if (existing.Count > 0) await _reviews.DeleteManyAsync(existing, autoSave: true);
        await _reviews.InsertAsync(review);
        return review;
    }

    public virtual async Task RevokeAsync(Guid employeeId, DateOnly date)
    {
        await _closedPeriods.ThrowIfIntersectsAsync(date, date);
        var existing = await _reviews.GetListAsync(employeeId, date);
        if (existing.Count > 0) await _reviews.DeleteManyAsync(existing);
    }
}
