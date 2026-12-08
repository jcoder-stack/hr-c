using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class OffScheduleReview_Tests
{
    private static readonly Guid EmployeeId = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 10, 4);

    private readonly IOffScheduleReviewRepository _reviews = Substitute.For<IOffScheduleReviewRepository>();
    private readonly IClosedPeriodGuard _guard = Substitute.For<IClosedPeriodGuard>();
    private readonly OffScheduleReviewManager _manager;

    public OffScheduleReview_Tests()
    {
        _manager = new OffScheduleReviewManager(_reviews, _guard);
        // 手工 new 出来的领域服务没有走容器的属性注入，CurrentTenant 要补上
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        _manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
    }

    private static List<DateTime> Punches(params string[] times)
        => times.Select(t => Day.ToDateTime(TimeOnly.Parse(t))).ToList();

    private static OffScheduleReview NewReview(OffScheduleReason reason = OffScheduleReason.Overtime, string? note = null)
        => new(Guid.NewGuid(), null, EmployeeId, Day, reason, note, Punches("08:02", "17:35"));

    [Theory]
    [InlineData(new[] { "08:02", "17:35" }, true)]
    [InlineData(new[] { "17:35", "08:02" }, true)]
    [InlineData(new[] { "08:02" }, false)]
    [InlineData(new[] { "08:02", "17:35", "19:00" }, false)]
    [InlineData(new[] { "08:03", "17:35" }, false)]
    public void IsCurrent_compares_unscheduled_punches(string[] now, bool expected)
        => NewReview().IsCurrent(Punches(now)).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Other_without_note_is_refused(string? note)
        => Should.Throw<BusinessException>(() => NewReview(OffScheduleReason.Other, note));

    [Fact]
    public void Undefined_reason_is_refused()
        => Should.Throw<ArgumentOutOfRangeException>(() => NewReview((OffScheduleReason)7, "备注"));

    [Fact]
    public async Task Marking_twice_keeps_one_record()
    {
        var first = NewReview(OffScheduleReason.Overtime);
        _reviews.GetListAsync(EmployeeId, Day).Returns(new List<OffScheduleReview>(), new List<OffScheduleReview> { first });

        await _manager.MarkAsync(EmployeeId, Day, OffScheduleReason.Overtime, null, Punches("08:02", "17:35"));
        await _manager.MarkAsync(EmployeeId, Day, OffScheduleReason.Incidental, null, Punches("08:02", "17:35"));

        await _reviews.Received(1).DeleteManyAsync(Arg.Is<IEnumerable<OffScheduleReview>>(x => x.SequenceEqual(new[] { first })), true, Arg.Any<CancellationToken>());
        await _reviews.Received(2).InsertAsync(Arg.Any<OffScheduleReview>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Duplicate_records_are_all_replaced_by_mark_and_all_removed_by_revoke()
    {
        // host 侧 TenantId 为 null，唯一索引拦不住并发首次标记，同一人天可能已有两条
        var duplicates = new List<OffScheduleReview> { NewReview(OffScheduleReason.Overtime), NewReview(OffScheduleReason.Incidental) };
        _reviews.GetListAsync(EmployeeId, Day).Returns(duplicates);

        await _manager.MarkAsync(EmployeeId, Day, OffScheduleReason.Overtime, null, Punches("08:02", "17:35"));
        await _manager.RevokeAsync(EmployeeId, Day);

        await _reviews.Received(1).DeleteManyAsync(Arg.Is<IEnumerable<OffScheduleReview>>(x => x.SequenceEqual(duplicates)), true, Arg.Any<CancellationToken>());
        await _reviews.Received(1).DeleteManyAsync(Arg.Is<IEnumerable<OffScheduleReview>>(x => x.SequenceEqual(duplicates)), false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Revoke_without_record_is_silent()
    {
        _reviews.GetListAsync(EmployeeId, Day).Returns(new List<OffScheduleReview>());

        await _manager.RevokeAsync(EmployeeId, Day);

        await _reviews.DidNotReceiveWithAnyArgs().DeleteManyAsync(default!);
    }

    [Fact]
    public async Task Closed_period_refuses_mark_and_revoke()
    {
        _guard.ThrowIfIntersectsAsync(Day, Day).Returns(Task.FromException(new BusinessException("closed")));

        await Should.ThrowAsync<BusinessException>(() => _manager.MarkAsync(EmployeeId, Day, OffScheduleReason.Overtime, null, Punches("08:02")));
        await Should.ThrowAsync<BusinessException>(() => _manager.RevokeAsync(EmployeeId, Day));

        _reviews.ReceivedCalls().ShouldBeEmpty();
    }
}
