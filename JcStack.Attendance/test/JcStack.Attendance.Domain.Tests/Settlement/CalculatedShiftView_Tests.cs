using System;
using System.Collections.Generic;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Domain.Settlement;

public class CalculatedShiftView_Tests
{
    private static readonly DateOnly Day = new(2026, 7, 31);
    private static DateTime At(int hour, int minute, int dayOffset = 0) => Day.ToDateTime(new TimeOnly(hour, minute)).AddDays(dayOffset);
    private static PairingPunch Punch(DateTime at, PunchType side) => new(at.ToString("O"), at, side, false);

    // emp04a 7/31：企微两张都记上班，配不出卡对；核算按时刻挑 08:37 上、17:29 下
    private static readonly ActualShift TwoCheckIns = new(null, null, null,
        new[] { Punch(At(8, 37), PunchType.CheckIn), Punch(At(17, 29), PunchType.CheckIn) });

    [Fact]
    public void A_calculated_workday_shows_the_punches_the_calculation_used()
    {
        var view = CalculatedShiftView.Apply(TwoCheckIns, new[] { (In: (DateTime?)At(8, 37), Out: (DateTime?)At(17, 29)) },
            workday: true, freeShift: false, shiftMismatch: false, scheduledCrossesMidnight: false);

        view.Label.ShouldBe(ActualShiftLabel.Day);
        view.Start.ShouldBe(At(8, 37));
        view.End.ShouldBe(At(17, 29));
        view.Unpaired.ShouldBeEmpty();
    }

    [Fact]
    public void Punches_the_calculation_did_not_use_stay_unpaired()
    {
        var paired = new ActualShift(ActualShiftLabel.Day, At(8, 41), At(19, 1), new[] { Punch(At(19, 28), PunchType.CheckIn) });
        var view = CalculatedShiftView.Apply(paired, new[] { (In: (DateTime?)At(8, 41), Out: (DateTime?)At(19, 1)) },
            workday: true, freeShift: false, shiftMismatch: false, scheduledCrossesMidnight: false);

        view.Unpaired.Count.ShouldBe(1);
        view.Unpaired[0].AtLocal.ShouldBe(At(19, 28));
    }

    [Theory]
    [InlineData(true, false, false, true)]    // 判了班次与打卡不符：核算挑的卡本身就是错的，照旧看实际配对（排白打夜要显示夜）
    [InlineData(false, false, false, false)]  // 休息日没有可用的核算
    [InlineData(true, true, false, false)]    // 自由打卡班按首末卡，另有口径
    [InlineData(true, false, true, false)]    // 只挑到上班卡（缺下班卡），说不出时段
    public void Falls_back_to_the_punch_pairing(bool workday, bool freeShift, bool missingCheckOut, bool shiftMismatch)
    {
        var night = new ActualShift(ActualShiftLabel.Night, At(19, 40), At(8, 3, 1), Array.Empty<PairingPunch>());
        var segments = new[] { (In: (DateTime?)At(8, 7), Out: missingCheckOut ? (DateTime?)null : At(19, 49)) };

        CalculatedShiftView.Apply(night, segments, workday, freeShift, shiftMismatch, scheduledCrossesMidnight: false).ShouldBe(night);
    }

    [Fact]
    public void A_scheduled_night_shift_is_labelled_night()
    {
        var view = CalculatedShiftView.Apply(TwoCheckIns, new[] { (In: (DateTime?)At(19, 55), Out: (DateTime?)At(8, 2, 1)) },
            workday: true, freeShift: false, shiftMismatch: false, scheduledCrossesMidnight: true);

        view.Label.ShouldBe(ActualShiftLabel.Night);
        view.End.ShouldBe(At(8, 2, 1));
    }
}
