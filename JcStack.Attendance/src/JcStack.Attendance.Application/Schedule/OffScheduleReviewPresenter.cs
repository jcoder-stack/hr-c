using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Users;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Schedule;

/// <summary>给「没排班有打卡」的天配上核对记录：只留与当天现在判出的没排上班的卡一致的那些，打卡变了的记录视同没有。</summary>
public class OffScheduleReviewPresenter : ITransientDependency
{
    private readonly IOffScheduleReviewRepository _reviews;
    private readonly IUserDisplayNameResolver _users;

    public OffScheduleReviewPresenter(IOffScheduleReviewRepository reviews, IUserDisplayNameResolver users)
    {
        _reviews = reviews;
        _users = users;
    }

    public virtual async Task<Dictionary<(Guid EmployeeId, DateOnly Date), OffScheduleReviewDto>> CurrentAsync(IEnumerable<EmployeePunchDay> days)
    {
        var offDays = days.Where(d => d.NeedsCheck).ToList();
        if (offDays.Count == 0) return new();

        var reviews = (await _reviews.GetListAsync(offDays.Min(d => d.Date), offDays.Max(d => d.Date), offDays.Select(d => d.EmployeeId).Distinct().ToList()))
            // 并发首次标记可能留下多条有效记录，以最后标的为准
            .GroupBy(r => (r.EmployeeId, r.Date))
            .ToDictionary(g => g.Key, g => g.MaxBy(r => r.CreationTime)!);
        var current = offDays
            .Select(d => (d.EmployeeId, d.Date, Review: reviews.GetValueOrDefault((d.EmployeeId, d.Date)), d.Unscheduled))
            .Where(x => x.Review != null && x.Review.IsCurrent(x.Unscheduled))
            .Select(x => x.Review!)
            .ToList();
        var names = await _users.ResolveAsync(current.Where(r => r.CreatorId.HasValue).Select(r => r.CreatorId!.Value).Distinct().ToList());
        return current.ToDictionary(r => (r.EmployeeId, r.Date), r => new OffScheduleReviewDto
        {
            Reason = r.Reason, Note = r.Note, ReviewedAt = r.CreationTime,
            ReviewerName = r.CreatorId is { } creator ? names.GetValueOrDefault(creator) : null
        });
    }
}
