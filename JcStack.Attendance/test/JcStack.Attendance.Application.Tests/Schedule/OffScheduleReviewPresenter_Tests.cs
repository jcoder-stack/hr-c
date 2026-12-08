using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Users;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class OffScheduleReviewPresenter_Tests
{
    private static readonly Guid EmployeeId = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 10, 4);
    private static readonly IReadOnlyList<DateTime> Punches = new[] { Day.ToDateTime(new TimeOnly(8, 2)), Day.ToDateTime(new TimeOnly(17, 35)) };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Duplicate_records_for_one_day_resolve_to_the_latest_mark(bool laterListedFirst)
    {
        // host 侧 TenantId 为 null，唯一索引拦不住并发首次标记，同一人天可能有两条有效记录
        var earlier = Review(OffScheduleReason.Overtime, new DateTime(2026, 10, 5, 9, 0, 0));
        var later = Review(OffScheduleReason.Incidental, new DateTime(2026, 10, 5, 9, 0, 1));
        var reviews = Substitute.For<IOffScheduleReviewRepository>();
        reviews.GetListAsync(Day, Day, Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>()).Returns(laterListedFirst ? new List<OffScheduleReview> { later, earlier } : new List<OffScheduleReview> { earlier, later });
        var users = Substitute.For<IUserDisplayNameResolver>();
        users.ResolveAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, string>());
        var day = new EmployeePunchDay(Day, EmployeeId, null, null, null, null, null, null, Punches, Punches);

        var current = await new OffScheduleReviewPresenter(reviews, users).CurrentAsync(new[] { day });

        current[(EmployeeId, Day)].Reason.ShouldBe(OffScheduleReason.Incidental);
    }

    private static OffScheduleReview Review(OffScheduleReason reason, DateTime createdAt)
    {
        var review = new OffScheduleReview(Guid.NewGuid(), null, EmployeeId, Day, reason, null, Punches);
        ObjectHelper.TrySetProperty(review, r => r.CreationTime, () => createdAt);
        return review;
    }
}
