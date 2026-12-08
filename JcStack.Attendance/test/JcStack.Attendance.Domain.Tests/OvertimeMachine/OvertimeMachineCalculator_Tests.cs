using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineCalculator_Tests
{
    private static readonly Guid Group = Guid.NewGuid();
    private static readonly DateOnly Mon = new(2026, 11, 2);

    private static int M(int h, int m) => h * 60 + m;

    private static MachineDayContext Work(TimeSpan? start = null, TimeSpan? cutoff = null) =>
        new(true, true, Group, new MachineRule(start ?? TimeSpan.FromHours(19), cutoff ?? TimeSpan.FromHours(5)), true);

    private static MachineDayContext Rest() =>
        new(true, false, Group, new MachineRule(TimeSpan.FromHours(19), TimeSpan.FromHours(5)), true);

    private static readonly MachineDayContext None = new(false, false, null, null, true);

    private static MachineDay Single(MachineDayContext ctx, params (DateOnly, int)[] cards) =>
        OvertimeMachineCalculator.Calculate(cards, _ => ctx).Single();

    [Theory]
    [InlineData(19, 0, 21, 5, 125)]
    [InlineData(18, 30, 21, 19, 169)]
    public void Workday_minutes_run_from_rule_start_to_last_card_unrounded(int sh, int sm, int ch, int cm, int expected)
    {
        var day = Single(Work(new TimeSpan(sh, sm, 0)), (Mon, M(ch, cm)));
        day.Minutes.ShouldBe(expected);
        day.Issue.ShouldBe(OvertimeMachineIssue.None);
        day.Start.ShouldBe(Mon.ToDateTime(TimeOnly.MinValue).AddHours(sh).AddMinutes(sm));
    }

    [Fact]
    public void Workday_uses_last_card_not_first()
    {
        var day = Single(Work(), (Mon, M(19, 14)), (Mon, M(22, 41)));
        day.Minutes.ShouldBe(221);
        day.End.ShouldBe(Mon.ToDateTime(TimeOnly.MinValue).AddMinutes(M(22, 41)));
    }

    [Fact]
    public void Workday_card_before_start_does_not_reduce_overtime()
    {
        Single(Work(), (Mon, M(9, 58)), (Mon, M(22, 32))).Minutes.ShouldBe(212);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(19, 0)]
    public void Workday_with_no_card_after_start_is_zero_and_flagged(int h, int m)
    {
        var day = Single(Work(), (Mon, M(h, m)));
        day.Minutes.ShouldBe(0);
        day.Issue.ShouldBe(OvertimeMachineIssue.OnlyBeforeStart);
        day.Start.ShouldBeNull();
        day.End.ShouldBeNull();
    }

    [Fact]
    public void Early_morning_card_belongs_to_previous_day_and_counts_past_24h()
    {
        var thu = Mon.AddDays(3);
        var days = OvertimeMachineCalculator.Calculate(new[] { (thu, M(19, 0)), (thu.AddDays(1), M(0, 39)) }, _ => Work());
        days.Count.ShouldBe(1);
        days[0].Date.ShouldBe(thu);
        days[0].Minutes.ShouldBe(339);
    }

    [Fact]
    public void Early_morning_card_shifts_the_previous_days_last_card()
    {
        var d12 = new DateOnly(2026, 11, 12);
        var d13 = d12.AddDays(1);
        var days = OvertimeMachineCalculator.Calculate(
            new[] { (d12, M(22, 3)), (d13, M(1, 31)), (d13, M(21, 13)) }, _ => Work());
        days.Select(d => (d.Date, d.Minutes)).ShouldBe(new[] { (d12, 391), (d13, 133) });
    }

    [Fact]
    public void Card_exactly_at_cutoff_belongs_to_its_own_day()
    {
        var day = Single(Work(), (Mon, M(5, 0)));
        day.Date.ShouldBe(Mon);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Early_card_stays_on_its_day_when_previous_day_has_no_rule_or_schedule(bool noSchedule)
    {
        var tue = Mon.AddDays(1);
        var days = OvertimeMachineCalculator.Calculate(new[] { (tue, M(0, 39)) }, d =>
            d == Mon ? (noSchedule ? None : new MachineDayContext(true, true, Group, null, true)) : Work());
        days.Single().Date.ShouldBe(tue);
    }

    [Fact]
    public void Unemployed_previous_day_does_not_attract_cards()
    {
        var tue = Mon.AddDays(1);
        var days = OvertimeMachineCalculator.Calculate(new[] { (tue, M(0, 39)) }, d =>
            d == Mon ? new MachineDayContext(true, true, Group, Work().Rule, false) : Work());
        days.Single().Date.ShouldBe(tue);
    }

    [Theory]
    [InlineData(9, 12, 16, 47, 455)]
    [InlineData(8, 14, 18, 6, 592)]
    public void Rest_day_without_lunch_configured_is_last_minus_first(int h1, int m1, int h2, int m2, int expected)
    {
        var sat = Mon.AddDays(5);
        var day = Single(Rest(), (sat, M(h1, m1)), (sat, M(h2, m2)));
        day.Minutes.ShouldBe(expected);
        day.Issue.ShouldBe(OvertimeMachineIssue.None);
        day.IsWorkday.ShouldBeFalse();
    }

    /// <summary>末卡钟点超过 24 小时即次日凌晨。</summary>
    [Theory]
    [InlineData(9, 12, 16, 47, 365, 90)]
    [InlineData(8, 14, 18, 6, 502, 90)]
    [InlineData(9, 0, 25, 0, 870, 90)]
    [InlineData(12, 0, 13, 30, 0, 90)]
    [InlineData(9, 34, 13, 9, 215, 0)]
    [InlineData(8, 56, 12, 17, 201, 0)]
    [InlineData(12, 30, 18, 0, 330, 0)]
    [InlineData(14, 16, 14, 24, 8, 0)]
    public void Rest_day_deducts_lunch_only_when_the_span_covers_all_of_it(int h1, int m1, int h2, int m2, int minutes, int lunch)
    {
        var sat = Mon.AddDays(5);
        var rule = new MachineRule(TimeSpan.FromHours(19), TimeSpan.FromHours(5), null, TimeSpan.FromHours(12), TimeSpan.FromHours(13.5));
        var day = Single(new MachineDayContext(true, false, Group, rule, true), (sat, M(h1, m1)), (sat.AddDays(h2 / 24), M(h2 % 24, m2)));

        (day.Minutes, day.LunchMinutes).ShouldBe((minutes, lunch));
    }

    [Fact]
    public void Workday_never_deducts_lunch()
    {
        var rule = new MachineRule(TimeSpan.FromHours(11), TimeSpan.FromHours(5), null, TimeSpan.FromHours(12), TimeSpan.FromHours(13.5));
        Single(new MachineDayContext(true, true, Group, rule, true), (Mon, M(9, 0)), (Mon, M(15, 0))).Minutes.ShouldBe(240);
    }

    [Fact]
    public void Rest_day_overnight_second_card_counts_into_same_day()
    {
        var sat = Mon.AddDays(5);
        var day = Single(Rest(), (sat, M(9, 12)), (sat.AddDays(1), M(0, 30)));
        day.Minutes.ShouldBe(918);
        day.Date.ShouldBe(sat);
    }

    [Fact]
    public void Rest_day_single_card_is_zero_and_flagged_even_when_given_twice()
    {
        var sat = Mon.AddDays(5);
        var day = Single(Rest(), (sat, M(14, 10)), (sat, M(14, 10)));
        day.Minutes.ShouldBe(0);
        day.Issue.ShouldBe(OvertimeMachineIssue.SinglePunchOnRestDay);
        day.Punches.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(0, OvertimeMachineIssue.NoSchedule)]
    [InlineData(1, OvertimeMachineIssue.NoRule)]
    [InlineData(2, OvertimeMachineIssue.NotEmployed)]
    public void Days_that_cannot_be_counted_are_zero_with_their_reason(int kind, OvertimeMachineIssue expected)
    {
        MachineDayContext ctx = kind switch
        {
            0 => None,
            1 => new MachineDayContext(true, true, Group, null, true),
            _ => new MachineDayContext(true, true, Group, Work().Rule, false)
        };
        var day = Single(ctx, (Mon, M(21, 0)));
        day.Minutes.ShouldBe(0);
        day.Issue.ShouldBe(expected);
    }

    [Theory]
    [InlineData(21, 5)]
    [InlineData(18, 30)]
    public void Workday_with_rule_gives_rule_start_whether_or_not_counted(int h, int m) =>
        Single(Work(), (Mon, M(h, m))).RuleStartTime.ShouldBe(Mon.ToDateTime(new TimeOnly(19, 0)));

    [Fact]
    public void Days_without_an_applicable_workday_rule_have_no_rule_start()
    {
        var contexts = new[]
        {
            Rest(), None, new MachineDayContext(true, true, Group, null, true), new MachineDayContext(true, true, Group, Work().Rule, false)
        };
        contexts.Select(c => Single(c, (Mon, M(9, 0)), (Mon, M(21, 0))).RuleStartTime).ShouldAllBe(t => t == null);
    }

    [Fact]
    public void Unemployed_wins_over_missing_schedule()
    {
        Single(new MachineDayContext(false, false, null, null, false), (Mon, M(21, 0)))
            .Issue.ShouldBe(OvertimeMachineIssue.NotEmployed);
    }

    [Fact]
    public void Rule_applies_only_from_its_effective_day()
    {
        var ten = new DateOnly(2026, 11, 10);
        var nine = ten.AddDays(-1);
        var days = OvertimeMachineCalculator.Calculate(new[] { (nine, M(21, 0)), (ten, M(21, 0)) },
            d => d >= ten ? Work() : new MachineDayContext(true, true, Group, null, true));
        days.Select(d => (d.Minutes, d.Issue)).ShouldBe(new[]
        {
            (0, OvertimeMachineIssue.NoRule), (120, OvertimeMachineIssue.None)
        });
    }

    /// <summary>首卡 8:30；第二张卡的钟点超过 24 小时即次日凌晨。</summary>
    [Theory]
    [InlineData(true, null, 19, 5, 5)]
    [InlineData(true, 19.5, 19, 30, 30)]
    [InlineData(true, 19.5, 19, 29, 0)]
    [InlineData(true, 19.5, 25, 52, 412)]
    [InlineData(true, 19.5, 18, 59, 0)]
    [InlineData(false, 19.5, 12, 0, 210)]
    [InlineData(false, null, 12, 0, 210)]
    public void Threshold_zeroes_only_workdays_whose_last_card_is_earlier(bool workday, double? threshold, int hour, int minute, int expected)
    {
        var rule = new MachineRule(TimeSpan.FromHours(19), TimeSpan.FromHours(5), threshold is { } t ? TimeSpan.FromHours(t) : null);
        var day = Single(new MachineDayContext(true, workday, Group, rule, true), (Mon, M(8, 30)), (Mon.AddDays(hour / 24), M(hour % 24, minute)));

        day.ThresholdMinutes.ShouldBe(expected);
    }
}
