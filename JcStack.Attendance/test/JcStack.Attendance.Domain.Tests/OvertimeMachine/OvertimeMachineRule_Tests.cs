using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineRule_Tests
{
    private static OvertimeMachineRule NewRule() => new(Guid.NewGuid(), null, Guid.NewGuid(), new DateOnly(2026, 11, 1));

    [Fact]
    public void Stop_clears_all_times_so_the_group_is_not_counted()
    {
        var rule = NewRule();
        rule.SetTimes(TimeSpan.FromHours(19), TimeSpan.FromHours(5), new TimeSpan(19, 40, 0), TimeSpan.FromHours(12), TimeSpan.FromHours(13.5));

        rule.Stop();

        rule.StartTime.ShouldBeNull();
        rule.NightCutoff.ShouldBeNull();
        rule.MinLastPunch.ShouldBeNull();
        rule.LunchStart.ShouldBeNull();
        rule.LunchEnd.ShouldBeNull();
    }

    [Theory]
    [InlineData(19, 5, true)]
    [InlineData(0, 0.5, false)]
    [InlineData(24, 5, false)]
    [InlineData(-1, 5, false)]
    [InlineData(19, 0, false)]
    [InlineData(19, 19, false)]
    [InlineData(19, 20, false)]
    public void Start_must_be_within_a_day_and_cutoff_between_midnight_and_start(double start, double cutoff, bool valid)
    {
        var rule = NewRule();
        Action act = () => rule.SetTimes(TimeSpan.FromHours(start), TimeSpan.FromHours(cutoff));
        if (valid) act();
        else act.ShouldThrow<BusinessException>().Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineRuleTimesInvalid);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(19.5, true)]
    [InlineData(19d, false)]
    [InlineData(18.5, false)]
    [InlineData(24d, false)]
    public void Last_punch_threshold_is_optional_and_after_start_on_the_same_day(double? threshold, bool valid)
    {
        var rule = NewRule();
        Action act = () => rule.SetTimes(TimeSpan.FromHours(19), TimeSpan.FromHours(5), threshold is { } t ? TimeSpan.FromHours(t) : null);
        if (valid) act();
        else act.ShouldThrow<BusinessException>().Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineRuleMinLastPunchInvalid);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(12d, 13.5, true)]
    [InlineData(12d, null, false)]
    [InlineData(null, 13.5, false)]
    [InlineData(13d, 13d, false)]
    [InlineData(-1d, 13d, false)]
    [InlineData(12d, 24d, false)]
    public void Lunch_is_optional_and_needs_both_ends_in_order_on_the_same_day(double? from, double? to, bool valid)
    {
        var rule = NewRule();
        TimeSpan? Hours(double? h) => h is { } v ? TimeSpan.FromHours(v) : null;
        Action act = () => rule.SetTimes(TimeSpan.FromHours(19), TimeSpan.FromHours(5), null, Hours(from), Hours(to));
        if (valid) act();
        else act.ShouldThrow<BusinessException>().Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineRuleLunchInvalid);
    }
}
