using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class AttendanceGroupVersion_Tests
{
    private static readonly Guid ShiftA = Guid.NewGuid();
    private static readonly Guid ShiftB = Guid.NewGuid();

    private static AttendanceGroupRules Rules(string name, Guid? shiftId = null, string? calendar = null) => new(
        name, WorkPattern.Weekly(shiftId ?? ShiftA, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), calendar, null,
        false, Array.Empty<OvertimeRule>(), null, null, true, SettlementMode.System, null, null, null, null);

    private static AttendanceGroup GroupWithTimeline(params (string? From, AttendanceGroupRules Rules)[] entries)
    {
        var g = new AttendanceGroup(Guid.NewGuid(), null, "AG-V", "初始", WorkPattern.Weekly(ShiftA, new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
        g.ReplaceTimeline(entries.Select(e => (e.From == null ? (DateOnly?)null : DateOnly.Parse(e.From), e.Rules)).ToList());
        return g;
    }

    private static AttendanceGroup GroupWithTimeline(params (string From, string Name)[] entries)
        => GroupWithTimeline(entries.Select(e => ((string?)e.From, Rules(e.Name))).ToArray());

    private static IReadOnlyList<(DateOnly? From, AttendanceGroupRules Rules)> Insert(
        IReadOnlyList<(DateOnly? From, AttendanceGroupRules Rules)> timeline, string from, string name)
        => timeline.Append((DateOnly.Parse(from), Rules(name))).ToList();

    // 时间线：一开始用 A，11-01 起改用 B
    [Theory]
    [InlineData("2026-10-15", true, true)]    // 今天用 A，B 将要生效
    [InlineData("2026-11-01", false, true)]   // A 已被接替
    [InlineData("2026-12-15", false, true)]
    public void ShiftIdsInUseFrom_counts_todays_and_upcoming_versions_only(string today, bool usesA, bool usesB)
    {
        var g = GroupWithTimeline((null, Rules("v1", ShiftA)), ("2026-11-01", Rules("v2", ShiftB)));

        var inUse = g.ShiftIdsInUseFrom(DateOnly.Parse(today));

        inUse.Contains(ShiftA).ShouldBe(usesA);
        inUse.Contains(ShiftB).ShouldBe(usesB);
    }

    [Theory]
    [InlineData("2026-10-05", "v1")]
    [InlineData("2026-10-31", "v1")]
    [InlineData("2026-11-01", "v2")]
    [InlineData("2026-12-15", "v2")]
    [InlineData("2026-09-01", "v1")]   // 早于第一版：用第一版
    public void AsOf_picks_version_by_date(string date, string expectedName)
    {
        var g = GroupWithTimeline(("2026-10-01", "v1"), ("2026-11-01", "v2"));
        g.AsOf(DateOnly.Parse(date)).Name.ShouldBe(expectedName);
    }

    [Fact]
    public void Versions_Theory_root_is_always_latest_after_insert_in_middle()
    {
        var g = GroupWithTimeline(("2026-10-01", "v1"), ("2026-11-01", "v3"));
        g.ReplaceTimeline(Insert(g.Timeline(), "2026-10-20", "v2"));
        g.Name.ShouldBe("v3");
        g.RulesEffectiveFrom.ShouldBe(new DateOnly(2026, 11, 1));
        g.AsOf(new DateOnly(2026, 10, 25)).Name.ShouldBe("v2");
        g.Versions.Select(v => v.EffectiveFrom).ShouldBe(new DateOnly?[] { new(2026, 10, 1), new(2026, 10, 20) });
    }

    [Fact]
    public void Older_version_view_keeps_root_identity_and_refuses_changes()
    {
        var g = GroupWithTimeline(("2026-10-01", "v1"), ("2026-11-01", "v2"));
        var view = g.AsOf(new DateOnly(2026, 10, 5));

        view.Id.ShouldBe(g.Id);
        view.Code.ShouldBe("AG-V");
        // 核算按天取版本，同一版的视图不应逐天新建
        g.AsOf(new DateOnly(2026, 10, 20)).ShouldBeSameAs(view);
        Should.Throw<InvalidOperationException>(() => view.SetName("改名"));
        Should.Throw<InvalidOperationException>(() => view.SetGenerateIssues(false));
        g.AsOf(new DateOnly(2026, 11, 5)).ShouldBeSameAs(g);
    }

    [Fact]
    public void ReferencedShiftIds_union_all_versions()
    {
        var g = GroupWithTimeline(("2026-10-01", Rules("v1", ShiftA, "CAL-A")), ("2026-11-01", Rules("v2", ShiftB, "CAL-B")));

        g.ReferencedShiftIds.ShouldBe(new[] { ShiftA, ShiftB }, ignoreOrder: true);
        g.ReferencedCalendarCodes.ShouldBe(new[] { "CAL-A", "CAL-B" }, ignoreOrder: true);
    }

    [Fact]
    public void Timeline_must_have_entries_with_distinct_dates()
    {
        var g = GroupWithTimeline(("2026-10-01", "v1"));

        Should.Throw<ArgumentException>(() => g.ReplaceTimeline(Array.Empty<(DateOnly?, AttendanceGroupRules)>()));
        Should.Throw<ArgumentException>(() => g.ReplaceTimeline(Insert(g.Timeline(), "2026-10-01", "v1-dup")));
        Should.Throw<ArgumentException>(() => g.ReplaceTimeline(new (DateOnly?, AttendanceGroupRules)[] { (null, Rules("a")), (null, Rules("b")) }));
        g.Name.ShouldBe("v1");
    }

    [Fact]
    public void Invalid_entry_leaves_group_unchanged()
    {
        var g = GroupWithTimeline(("2026-10-01", "v1"));
        var badMatch = ShiftMatch.Create(new[]
        {
            new ShiftMatchCandidate(ShiftB, TimeSpan.FromHours(6), TimeSpan.FromHours(10)),
            new ShiftMatchCandidate(Guid.NewGuid(), TimeSpan.FromHours(10), TimeSpan.FromHours(14))
        });
        // 第一版合法、第二版的匹配候选不含模式班次：整条时间线都不落地
        var timeline = g.Timeline().Append((new DateOnly(2026, 11, 1), Rules("v2") with { ShiftMatch = badMatch })).ToList();

        Should.Throw<BusinessException>(() => g.ReplaceTimeline(timeline)).Code.ShouldBe(AttendanceErrorCodes.ShiftMatchInvalid);
        g.Name.ShouldBe("v1");
        g.Versions.ShouldBeEmpty();
        g.RulesEffectiveFrom.ShouldBe(new DateOnly(2026, 10, 1));
    }
}
