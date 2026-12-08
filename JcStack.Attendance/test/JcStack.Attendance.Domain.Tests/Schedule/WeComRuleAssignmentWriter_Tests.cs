using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class WeComRuleAssignmentWriter_Tests
{
    private static readonly Guid Machining = Guid.NewGuid();
    private static readonly Guid Office9 = Guid.NewGuid();

    private readonly IEmployeeAssignmentRepository _assignments = Substitute.For<IEmployeeAssignmentRepository>();
    private readonly IEmployeeRuleSpanRepository _spans = Substitute.For<IEmployeeRuleSpanRepository>();
    private readonly IRuleGroupMappingRepository _mappings = Substitute.For<IRuleGroupMappingRepository>();
    private readonly IClosedPeriodGuard _closed = Substitute.For<IClosedPeriodGuard>();
    private readonly ScheduleRegenerationRequester _regeneration = Substitute.For<ScheduleRegenerationRequester>(null, null, null);
    private readonly List<EmployeeAssignment> _stored = new();
    private readonly List<EmployeeRuleSpan> _storedSpans = new();
    private readonly WeComRuleAssignmentWriter _writer;

    public WeComRuleAssignmentWriter_Tests()
    {
        _mappings.GetListAsync(Arg.Any<CancellationToken>()).Returns(new List<RuleGroupMapping>
        {
            new(Guid.NewGuid(), null, "考勤组3", Machining, D(10, 1), null),
            new(Guid.NewGuid(), null, "考勤组6", Office9, D(10, 1), null),
        });
        _closed.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(new List<ClosedRange>());
        _assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(_ => _stored.ToList());
        _spans.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(_ => _storedSpans.ToList());

        _writer = new WeComRuleAssignmentWriter(_assignments, _spans,
            new RuleNameMatcher(_mappings, _spans, Substitute.For<Volo.Abp.Settings.ISettingProvider>()), _closed, _regeneration);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        _writer.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
    }

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private void Observed(Guid employeeId, string name, DateOnly from, DateOnly to) => _storedSpans.Add(new EmployeeRuleSpan(Guid.NewGuid(), null, employeeId, name, from, to));

    private EmployeeAssignment Stored(Guid employeeId, Guid groupId, DateOnly from, DateOnly? to, AssignmentSource source = AssignmentSource.WeComRule)
    {
        var row = new EmployeeAssignment(Guid.NewGuid(), null, employeeId, groupId, from, to, source, null);
        _stored.Add(row);
        return row;
    }

    [Fact]
    public async Task Writer_leaves_closed_dates_untouched()
    {
        // 10 月已封账：10/5 起改挂考勤组6 只能从 11/1 起生效，10 月仍是一车间组
        _closed.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(new List<ClosedRange> { new(D(10, 1), D(10, 31), "2026-10") });
        var employeeId = Guid.NewGuid();
        var row = Stored(employeeId, Machining, D(10, 1), null);
        Observed(employeeId, "考勤组3（一车间考勤）", D(10, 1), D(10, 3));
        Observed(employeeId, "考勤组6（职能考勤9点）", D(10, 5), D(11, 10));

        var affected = await _writer.RegenerateAsync([employeeId], D(10, 1), CancellationToken.None);

        affected.ShouldBe(new[] { employeeId });
        (row.EffectiveDate, row.ExpiryDate).ShouldBe((D(10, 1), (DateOnly?)D(10, 31)));
        await _assignments.Received(1).UpdateAsync(row, true, Arg.Any<CancellationToken>());
        await _assignments.Received(1).InsertAsync(
            Arg.Is<EmployeeAssignment>(a => a.EmployeeId == employeeId && a.AttendanceGroupId == Office9 && a.EffectiveDate == D(11, 1) && a.ExpiryDate == null
                                            && a.Source == AssignmentSource.WeComRule),
            Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await _regeneration.Received(1).RequestAsync(Arg.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { employeeId })), D(11, 1), null);
    }

    [Fact]
    public async Task Writer_requests_regeneration_only_for_changed_employees()
    {
        var unchanged = Guid.NewGuid();
        Stored(unchanged, Machining, D(10, 1), null);
        Observed(unchanged, "考勤组3（一车间考勤）", D(10, 1), D(10, 31));
        var changed = Guid.NewGuid();
        // 花名册分配不属于这个来源，不能被当成企微规则分配改写
        Stored(changed, Machining, D(10, 1), null, AssignmentSource.Roster);
        Observed(changed, "考勤组6（职能考勤9点）", D(10, 1), D(10, 31));

        var affected = await _writer.RegenerateAsync([unchanged, changed], D(10, 1), CancellationToken.None);

        affected.ShouldBe(new[] { changed });
        await _assignments.DidNotReceive().UpdateAsync(Arg.Any<EmployeeAssignment>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await _assignments.DidNotReceive().DeleteAsync(Arg.Any<EmployeeAssignment>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await _assignments.Received(1).InsertAsync(Arg.Is<EmployeeAssignment>(a => a.EmployeeId == changed && a.AttendanceGroupId == Office9),
            Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await _regeneration.Received(1).RequestAsync(Arg.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { changed })), D(10, 1), null);
    }
}
