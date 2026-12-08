using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using JcStack.Attendance.Schedule;
using NSubstitute;
using Shouldly;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace JcStack.Attendance.Directory;

public class EmployeeRuleSpanManager_Tests
{
    private static DateOnly D(int day) => new(2026, 1, day);

    private static List<(DateOnly Date, string RuleName)> Days(string ruleName, int from, int to)
        => Enumerable.Range(from, to - from + 1).Select(d => (D(d), ruleName)).ToList();

    public static IEnumerable<object[]> MergeCases()
    {
        // 连续同规则的天并成一段
        yield return new object[] { Array.Empty<(string, DateOnly, DateOnly)>(), Days("A", 1, 5), new[] { ("A", D(1), D(5)) } };
        // 接着已有段继续观测：延长
        yield return new object[] { new[] { ("A", D(1), D(10)) }, Days("A", 11, 12), new[] { ("A", D(1), D(12)) } };
        // 别的规则落在中间：拆成三段
        yield return new object[] { new[] { ("A", D(1), D(31)) }, Days("B", 15, 20), new[] { ("A", D(1), D(14)), ("B", D(15), D(20)), ("A", D(21), D(31)) } };
        // 被另一规则整段覆盖：替换
        yield return new object[] { new[] { ("A", D(1), D(10)) }, Days("B", 1, 10), new[] { ("B", D(1), D(10)) } };
        // 跨过观测窗口起点的历史段：截到窗口前一天
        yield return new object[] { new[] { ("A", D(1), D(20)) }, Days("B", 15, 25), new[] { ("A", D(1), D(14)), ("B", D(15), D(25)) } };
        // 同一天出现两次取最后一次，规则名去空白
        yield return new object[] { Array.Empty<(string, DateOnly, DateOnly)>(), new List<(DateOnly, string)> { (D(3), "A"), (D(3), " B ") }, new[] { ("B", D(3), D(3)) } };
    }

    [Theory]
    [MemberData(nameof(MergeCases))]
    public void Merge_Applies_The_Observations_On_Top_Of_The_Existing_Spans(
        (string, DateOnly, DateOnly)[] existing, List<(DateOnly, string)> observations, (string, DateOnly, DateOnly)[] expected)
        => EmployeeRuleSpanManager.Merge(existing, observations).ShouldBe(expected);

    [Fact]
    public async Task Should_Rebuild_From_The_Observations_Around_The_Window_And_Keep_Older_Spans()
    {
        // 观测表随导入无界增长：重并只碰窗口内的段，窗口外的段原样保留，所以不该把员工的全部历史观测拉进内存
        var employeeId = Guid.NewGuid();
        var history = new EmployeeRuleSpan(Guid.NewGuid(), null, employeeId, "A", new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 31));
        var stored = new List<EmployeeRuleObservation>
        {
            Observation(employeeId, new DateOnly(2025, 1, 5), "A"),
            Observation(employeeId, new DateOnly(2026, 9, 1), "B"),
            Observation(employeeId, new DateOnly(2026, 9, 2), "B")
        };

        var observations = Substitute.For<IEmployeeRuleObservationRepository>();
        observations.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(call => stored.Where(o => o.Date >= ((DateOnly?)call[1])!.Value && o.Date <= ((DateOnly?)call[2])!.Value).ToList());

        var spans = Substitute.For<IEmployeeRuleSpanRepository>();
        spans.GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new List<EmployeeRuleSpan> { history });
        var inserted = new List<EmployeeRuleSpan>();
        var deleted = new List<EmployeeRuleSpan>();
        _ = spans.InsertManyAsync(Arg.Do<IEnumerable<EmployeeRuleSpan>>(rows => inserted.AddRange(rows)), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        _ = spans.DeleteManyAsync(Arg.Do<IEnumerable<EmployeeRuleSpan>>(rows => deleted.AddRange(rows)), Arg.Any<bool>(), Arg.Any<CancellationToken>());

        await NewManager(spans, observations).RebuildAsync([employeeId], (new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 2)));

        await observations.Received(1).GetListByEmployeesAsync(Arg.Any<IReadOnlyCollection<Guid>>(),
            new DateOnly(2026, 9, 1).AddDays(-AttendanceConsts.RuleSpanRebuildBufferDays),
            new DateOnly(2026, 9, 2).AddDays(AttendanceConsts.RuleSpanRebuildBufferDays),
            Arg.Any<CancellationToken>());
        deleted.ShouldBeEmpty();
        (history.DateFrom, history.DateTo).ShouldBe((new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 31)));
        inserted.Select(s => (s.RuleName, s.DateFrom, s.DateTo)).ShouldBe(new[] { ("B", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 2)) });
    }

    private static EmployeeRuleObservation Observation(Guid employeeId, DateOnly date, string ruleName)
        => new(Guid.NewGuid(), null, Guid.NewGuid(), employeeId, date, ruleName);

    private static EmployeeRuleSpanManager NewManager(IEmployeeRuleSpanRepository spans, IEmployeeRuleObservationRepository observations)
    {
        var manager = new EmployeeRuleSpanManager(spans, observations, Substitute.For<WeComRuleAssignmentWriter>(null, null, null, null, null));
        // 手工 new 出来的领域服务没走容器的属性注入，取 CurrentTenant 前必须补上
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
        return manager;
    }
}
