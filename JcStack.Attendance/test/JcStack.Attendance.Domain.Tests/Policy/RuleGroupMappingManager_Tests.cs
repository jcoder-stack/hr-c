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
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace JcStack.Attendance.Policy;

public class RuleGroupMappingManager_Tests
{
    private static readonly Guid GroupA = Guid.NewGuid();
    private static readonly DateOnly ClosedThrough = new(2026, 9, 30);

    private readonly List<RuleGroupMapping> _rows = new();
    private readonly IRuleGroupMappingRepository _repository = Substitute.For<IRuleGroupMappingRepository>();
    private readonly IClosedPeriodGuard _guard = Substitute.For<IClosedPeriodGuard>();
    private readonly RuleGroupMappingManager _manager;

    public RuleGroupMappingManager_Tests()
    {
        _repository.GetListByNameKeyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => _rows.Where(r => string.Equals(RuleNameKey.Normalize(r.Name), ci.Arg<string>(), StringComparison.OrdinalIgnoreCase)).ToList());
        // 9 月及以前已封账
        _guard.ThrowIfIntersectsAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>())
            .Returns(ci => ci.ArgAt<DateOnly>(0) <= ClosedThrough
                ? Task.FromException(new BusinessException(AttendanceErrorCodes.PeriodClosed))
                : Task.CompletedTask);

        _manager = new RuleGroupMappingManager(_repository, _guard);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        services.AddSingleton<IGuidGenerator>(SimpleGuidGenerator.Instance);
        _manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
    }

    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static DateOnly? N(string? s) => s == null ? null : DateOnly.Parse(s);

    private RuleGroupMapping Existing(string name, string from, string? to = null)
    {
        var row = new RuleGroupMapping(Guid.NewGuid(), null, name, GroupA, D(from), N(to));
        _rows.Add(row);
        return row;
    }

    [Theory]
    // 去括号键相同、区间重叠
    [InlineData("考勤组6", "2026-10-01", null, "考勤组6", "2026-11-01", null, true)]
    [InlineData("考勤组6", "2026-10-01", "2026-10-31", "考勤组 6", "2026-10-31", null, true)]
    // 相邻区间允许
    [InlineData("考勤组6", "2026-10-01", "2026-10-31", "考勤组6", "2026-11-01", null, false)]
    // 完整名称与去括号键各管各的
    [InlineData("考勤组6", "2026-10-01", null, "考勤组6（销售）", "2026-10-01", null, false)]
    // 两条完整名称：同名冲突，只差括号内容不冲突
    [InlineData("考勤组6（销售）", "2026-10-01", null, "考勤组6（销售）", "2026-11-01", null, true)]
    [InlineData("考勤组6（销售）", "2026-10-01", null, "考勤组6（职能）", "2026-10-01", null, false)]
    public async Task Create_refuses_overlap_on_same_name(string existing, string existingFrom, string? existingTo, string name, string from, string? to, bool refused)
    {
        Existing(existing, existingFrom, existingTo);

        // 撞上的登记一直有效时换一句「起一直有效」的文案
        if (refused)
            (await Should.ThrowAsync<BusinessException>(() => _manager.CreateAsync(name, GroupA, D(from), N(to)))).Code
                .ShouldBe(existingTo == null ? AttendanceErrorCodes.RuleMappingOverlapOpenEnded : AttendanceErrorCodes.RuleMappingOverlap);
        else
            (await _manager.CreateAsync(name, GroupA, D(from), N(to))).Name.ShouldBe(name);
    }

    [Fact]
    public async Task Update_does_not_conflict_with_itself()
    {
        var row = Existing("考勤组6", "2026-10-01");

        await _manager.UpdateAsync(row, GroupA, D("2026-10-15"), null);

        row.EffectiveFrom.ShouldBe(D("2026-10-15"));
    }

    [Theory]
    [InlineData("2026-09-15", null)]
    [InlineData("2026-09-30", "2026-10-05")]
    public async Task Create_refuses_closed_dates(string from, string? to)
    {
        (await Should.ThrowAsync<BusinessException>(() => _manager.CreateAsync("考勤组6", GroupA, D(from), N(to)))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
    }

    [Theory]
    // 新区间触及封账
    [InlineData("2026-10-01", null, "2026-09-20", null, null)]
    // 旧区间触及封账、改组：封账日子的结果会变
    [InlineData("2026-09-01", null, "2026-09-01", null, "other")]
    // 旧区间触及封账、只把起始日挪出封账：封账日子的结果会变
    [InlineData("2026-09-01", null, "2026-10-01", null, null)]
    public async Task Update_refuses_change_on_closed_dates(string oldFrom, string? oldTo, string newFrom, string? newTo, string? otherGroup)
    {
        var row = Existing("考勤组6", oldFrom, oldTo);
        var group = otherGroup == null ? GroupA : Guid.NewGuid();

        (await Should.ThrowAsync<BusinessException>(() => _manager.UpdateAsync(row, group, D(newFrom), N(newTo)))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
    }

    [Fact]
    public async Task Ending_an_open_row_that_started_in_a_closed_period_is_allowed()
    {
        var row = Existing("考勤组6", "2026-07-01");

        await _manager.UpdateAsync(row, GroupA, D("2026-07-01"), D("2026-11-30"));

        row.EffectiveTo.ShouldBe(D("2026-11-30"));
    }

    [Theory]
    [InlineData("2026-09-01", true)]
    [InlineData("2026-10-01", false)]
    public async Task Delete_refuses_closed_dates(string from, bool refused)
    {
        var row = Existing("考勤组6", from);

        if (refused)
            (await Should.ThrowAsync<BusinessException>(() => _manager.DeleteAsync(row))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
        else
            await _manager.DeleteAsync(row);

        await _repository.Received(refused ? 0 : 1).DeleteAsync(row, Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }
}
