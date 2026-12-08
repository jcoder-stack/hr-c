using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Policy;

public class PolicyVersionManager_Tests
{
    private static readonly Guid ShiftA = Guid.NewGuid();
    // 今天按 2026-11-20 算，10 月及以前已封账
    private static readonly DateOnly Today = new(2026, 11, 20);
    private static readonly IReadOnlyList<ClosedRange> Closed = new[]
    {
        new ClosedRange(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), "2026-09"),
        new ClosedRange(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), "2026-10")
    };

    private readonly PolicyVersionManager _manager;
    private readonly IEmployeeDayScheduleRepository _schedules = Substitute.For<IEmployeeDayScheduleRepository>();

    public PolicyVersionManager_Tests()
    {
        var guard = Substitute.For<IClosedPeriodGuard>();
        guard.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>())
            .Returns(ci => (IReadOnlyList<ClosedRange>)Closed.Where(r => r.To >= ci.ArgAt<DateOnly>(0) && r.From <= ci.ArgAt<DateOnly>(1)).ToList());
        var timeZone = Substitute.For<ITenantTimeZoneProvider>();
        timeZone.GetAsync().Returns(TimeZoneInfo.Utc);
        var clock = Substitute.For<IClock>();
        clock.Now.Returns(Today.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc));

        _manager = new PolicyVersionManager(guard, timeZone, _schedules);
        var services = new ServiceCollection();
        services.AddSingleton(clock);
        _manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
    }

    private static DateOnly D(string s) => DateOnly.Parse(s);

    private static AttendanceGroupRules Rules(string name, int? lateGrace = null) => new(
        name, WorkPattern.Weekly(ShiftA, new[] { DayOfWeek.Sunday }), null, null,
        false, Array.Empty<OvertimeRule>(), null, null, true, SettlementMode.System, lateGrace, lateGrace.HasValue ? 30 : null, null, null);

    private static AttendanceGroup Group(params (string From, string Name)[] versions)
    {
        var g = new AttendanceGroup(Guid.NewGuid(), null, "AG-JJ", "考勤组3（一车间考勤）", WorkPattern.Weekly(ShiftA, new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
        g.ReplaceTimeline(versions.Select(v => ((DateOnly?)D(v.From), Rules(v.Name))).ToList());
        return g;
    }

    [Theory]
    // 修正 v1 的迟到阶梯：v1 覆盖 10/1–10/31，10 月已封账
    [InlineData("save", "2026-10-01", 2, AttendanceErrorCodes.PolicyVersionClosed)]
    // 新增一版 10-25 生效：生效日在封账日期内
    [InlineData("save", "2026-10-25", 2, AttendanceErrorCodes.PolicyVersionClosed)]
    // 删除 v2：它覆盖的 11 月未封账，删除后 v1 延续到 11 月
    [InlineData("delete", "2026-11-01", 2, null)]
    // 新增一版 12-01 生效
    [InlineData("save", "2026-12-01", 2, null)]
    // 删除唯一的一版
    [InlineData("delete", "2026-10-01", 1, AttendanceErrorCodes.PolicyVersionLast)]
    public async Task Edits_touching_closed_days_or_the_last_version_are_refused(string op, string date, int versionCount, string? expectedCode)
    {
        var group = versionCount == 2 ? Group(("2026-10-01", "v1"), ("2026-11-01", "v2")) : Group(("2026-10-01", "v1"));
        var before = group.Timeline();

        Task Act() => op == "save"
            ? _manager.SaveGroupRulesAsync(group, D(date), Rules("改", lateGrace: 10))
            : _manager.DeleteGroupVersionAsync(group, D(date));

        if (expectedCode == null)
        {
            await Act();
            group.Timeline().Count.ShouldBe(op == "save" ? versionCount + 1 : versionCount - 1);
        }
        else
        {
            (await Should.ThrowAsync<BusinessException>(Act)).Code.ShouldBe(expectedCode);
            group.Timeline().ShouldBe(before);
        }
    }

    [Theory]
    // 生效日等于某版生效日即修正这一版，区间是它覆盖的日子
    [InlineData("2026-11-01", "2026-11-01", "2026-11-30", 3)]
    // 其他日子起新增一版，区间到下一版生效日前一天
    [InlineData("2026-11-15", "2026-11-15", "2026-11-30", 4)]
    // 新增在最后：开放区间
    [InlineData("2027-01-01", "2027-01-01", null, 4)]
    public async Task Save_corrects_matching_version_or_adds_one_and_returns_the_days_it_changes(string effectiveFrom, string from, string? to, int versionsAfter)
    {
        var group = Group(("2026-10-01", "v1"), ("2026-11-01", "v2"), ("2026-12-01", "v3"));

        var range = await _manager.SaveGroupRulesAsync(group, D(effectiveFrom), Rules("新"));

        range.ShouldBe((D(from), to == null ? (DateOnly?)null : D(to)));
        group.Timeline().Count.ShouldBe(versionsAfter);
        group.AsOf(D(effectiveFrom)).Name.ShouldBe("新");
    }

    [Theory]
    // 已分版本：不填日期无法确定改哪一版
    [InlineData("save", 2)]
    [InlineData("delete", 2)]
    [InlineData("preview", 2)]
    // 唯一一版带生效日（上线迁移出来的版本）同样要填
    [InlineData("save", 1)]
    [InlineData("preview", 1)]
    public async Task A_missing_effective_date_is_refused_once_the_rules_have_dated_versions(string op, int versionCount)
    {
        var group = versionCount == 2 ? Group(("2026-11-01", "v1"), ("2026-12-01", "v2")) : Group(("2026-11-01", "v1"));
        var before = group.Timeline();

        Task Act() => op switch
        {
            "save" => _manager.SaveGroupRulesAsync(group, null, Rules("改")),
            "delete" => _manager.DeleteGroupVersionAsync(group, null),
            _ => Task.FromResult(_manager.RangeOfSave(group, null))
        };

        (await Should.ThrowAsync<BusinessException>(Act)).Code.ShouldBe(AttendanceErrorCodes.PolicyVersionDateRequired);
        group.Timeline().ShouldBe(before);
    }

    [Theory]
    // 开放区间的一版与生效日之后的封账周期相交，不论排没排过
    [InlineData("2026-08-01", false, "2026-09")]
    // 没有生效日的唯一一版：已封账月份里排过这个组（建组后补分配、随后封账），拒绝
    [InlineData(null, true, "2026-09")]
    // 没有生效日的唯一一版：上线后新建、已封账月份里没排过，改它不动任何定格结果
    [InlineData(null, false, null)]
    public async Task Correcting_a_version_is_refused_when_its_days_reach_into_a_closed_period(string? effectiveFrom, bool scheduledInClosed, string? closedCode)
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, "AG-NEW", "新组", WorkPattern.Weekly(ShiftA, new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
        DateOnly? from = effectiveFrom == null ? null : D(effectiveFrom);
        if (from != null) group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)> { (from, Rules("新组")) });
        _schedules.AnyByGroupWithinAsync(group.Id, Arg.Any<IReadOnlyList<ClosedRange>>()).Returns(scheduledInClosed);

        Task Act() => _manager.SaveGroupRulesAsync(group, from, Rules("新组", lateGrace: 10));

        if (closedCode == null)
        {
            await Act();
            group.AsOf(Today).LateAbsenceGraceMinutes.ShouldBe(10);
        }
        else
        {
            var ex = await Should.ThrowAsync<BusinessException>(Act);
            ex.Code.ShouldBe(AttendanceErrorCodes.PolicyVersionClosed);
            ex.Data["Code"].ShouldBe(closedCode);
        }
    }

    /// <summary>最早一版没有生效日、后面跟一版 12 月 1 日起的；已封账月份里没排过这个组。</summary>
    private static AttendanceGroup UndatedThenDecember()
    {
        var g = new AttendanceGroup(Guid.NewGuid(), null, "AG-NEW", "新组", WorkPattern.Weekly(ShiftA, new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
        g.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)> { (null, Rules("最早")), (D("2026-12-01"), Rules("十二月")) });
        return g;
    }

    [Theory]
    // 明说指没有生效日的那一版：修正它，动的是下一版生效之前的所有日子
    [InlineData("save", true, true)]
    [InlineData("delete", true, true)]
    // 不明说就仍然拒绝：空的生效日也可能是漏传
    [InlineData("save", false, false)]
    [InlineData("delete", false, false)]
    public async Task The_undated_first_version_can_be_changed_only_when_named_explicitly(string op, bool undated, bool allowed)
    {
        var group = UndatedThenDecember();

        Task<(DateOnly From, DateOnly? To)> Act() => op == "save"
            ? _manager.SaveGroupRulesAsync(group, null, Rules("改过"), undated)
            : _manager.DeleteGroupVersionAsync(group, null, undated);

        if (!allowed)
        {
            (await Should.ThrowAsync<BusinessException>(Act)).Code.ShouldBe(AttendanceErrorCodes.PolicyVersionDateRequired);
            group.AsOf(D("2026-11-20")).Name.ShouldBe("最早");
            return;
        }
        (await Act()).ShouldBe((DateOnly.MinValue, D("2026-11-30")));
        group.AsOf(D("2026-11-20")).Name.ShouldBe(op == "save" ? "改过" : "十二月");
        group.AsOf(D("2026-12-05")).Name.ShouldBe("十二月");
    }

    [Fact]
    public async Task Naming_the_undated_version_does_not_create_one_when_every_version_is_dated()
    {
        var group = Group(("2026-11-01", "v1"), ("2026-12-01", "v2"));

        var ex = await Should.ThrowAsync<BusinessException>(() => _manager.SaveGroupRulesAsync(group, null, Rules("改"), undated: true));

        ex.Code.ShouldBe(AttendanceErrorCodes.PolicyVersionDateRequired);
        group.Timeline().Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_undated_first_version_stays_frozen_where_a_closed_period_used_the_group()
    {
        var group = UndatedThenDecember();
        _schedules.AnyByGroupWithinAsync(group.Id, Arg.Any<IReadOnlyList<ClosedRange>>()).Returns(true);

        var ex = await Should.ThrowAsync<BusinessException>(() => _manager.SaveGroupRulesAsync(group, null, Rules("改过"), undated: true));

        ex.Code.ShouldBe(AttendanceErrorCodes.PolicyVersionClosed);
        group.AsOf(D("2026-11-20")).Name.ShouldBe("最早");
    }

    [Theory]
    // 删除中间一版：它覆盖的日子改由前一版接管
    [InlineData("2026-11-01", "2026-11-01", "2026-11-30")]
    // 删除最后一版：开放区间
    [InlineData("2026-12-01", "2026-12-01", null)]
    public async Task Delete_returns_the_days_the_deleted_version_covered(string effectiveFrom, string from, string? to)
    {
        var group = Group(("2026-10-01", "v1"), ("2026-11-01", "v2"), ("2026-12-01", "v3"));

        var range = await _manager.DeleteGroupVersionAsync(group, D(effectiveFrom));

        range.ShouldBe((D(from), to == null ? (DateOnly?)null : D(to)));
    }

    [Theory]
    // 排班模式变了：这一版剩下的日子要按新模式重排
    [InlineData(true)]
    // 只改判罚阶梯：排班行不变，不必重排
    [InlineData(false)]
    public async Task Editing_an_older_version_reschedules_its_remaining_days_only_when_the_schedule_changes(bool changeRestDays)
    {
        // 修正的不是组上最新一版，组上的字段不变，组自己察觉不到排班要重排
        var group = Group(("2026-11-01", "v1"), ("2026-12-01", "v2"));
        group.ClearLocalEvents();
        var edited = changeRestDays
            ? Rules("v1") with { WorkPattern = WorkPattern.Weekly(ShiftA, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }) }
            : Rules("v1", lateGrace: 10);

        await _manager.SaveGroupRulesAsync(group, D("2026-11-01"), edited);

        var dates = group.GetLocalEvents().Select(e => e.EventData).OfType<ScheduleInvalidatedEto>()
            .SelectMany(e => e.Dates ?? Array.Empty<DateOnly>()).ToList();
        if (changeRestDays)
        {
            dates.Min().ShouldBe(Today);
            dates.Max().ShouldBe(D("2026-11-30"));
        }
        else
        {
            group.GetLocalEvents().ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Rest_period_check_applies_to_an_older_shift_version()
    {
        var segments = new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(18)) };
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "S-A", "白班", segments, 0, 0, TimeSpan.FromHours(12), TimeSpan.FromHours(13));
        shift.ReplaceTimeline(new List<(DateOnly?, ShiftRules)> { (D("2026-11-01"), shift.CurrentRules()), (D("2026-12-01"), shift.CurrentRules() with { Name = "白班 v2" }) });
        var noRest = shift.CurrentRules() with { LunchStart = null, LunchEnd = null };

        // 10 小时不扣休息，超过 8 小时的标准工作日
        var ex = await Should.ThrowAsync<BusinessException>(() => _manager.SaveShiftRulesAsync(shift, D("2026-11-01"), noRest, standardWorkdayMinutes: 480));

        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftRestPeriodInvalid);
    }
}
