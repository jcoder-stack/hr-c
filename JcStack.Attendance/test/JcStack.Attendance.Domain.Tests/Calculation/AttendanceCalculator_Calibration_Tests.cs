using System.Linq;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_Calibration_Tests
{
    private const WeComPunchMark None = WeComPunchMark.None, Invalid = WeComPunchMark.Invalid, Calibrated = WeComPunchMark.Calibrated;
    private const PunchType In = PunchType.CheckIn, Out = PunchType.CheckOut;

    [Fact]
    public void A_Calibrated_Checkout_Supersedes_The_Invalid_Real_Checkout_Even_When_It_Is_Earlier()
    {
        // 弹性班 08:38 到、应下班 18:08；管理员把 18:03 的真实卡校准成 17:30，就按 17:30 判
        var r = For(FLR()).Ladder(null, null, null, null)
            .WeComPunch("08:38", In, None).WeComPunch("17:30", Out, Calibrated).WeComPunch("18:03", Out, Invalid).Run();

        r.Segments[^1].CheckOutUtc.ShouldBe(Utc("17:30"));
        r.Figures.EarlyLeaveMinutes.ShouldBe(38);
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.CalibrationSuperseded);
    }

    [Fact]
    public void A_Calibrated_Checkin_Supersedes_The_Invalid_Late_Real_Checkin()
    {
        var r = For(FX2()).WeComPunch("08:00", In, Calibrated).WeComPunch("09:38", In, Invalid).WeComPunch("17:33", Out, None).Run();

        r.Segments[0].CheckInUtc.ShouldBe(Utc("08:00"));
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.CalibrationSuperseded);
    }

    [Fact]
    public void An_Invalid_Punch_Not_Superseded_By_A_Calibration_Still_Counts()
    {
        // 只校准了上班；18:30 的失效下班卡不是被这次校准取代的，照常当出卡
        var otherSide = For(FX2()).WeComPunch("08:00", In, Calibrated).WeComPunch("17:00", Out, None).WeComPunch("18:30", Out, Invalid).Run();
        otherSide.Segments[0].CheckOutUtc.ShouldBe(Utc("18:30"));
        otherSide.Warnings.ShouldNotContain(w => w.Code == WarningCodes.CalibrationSuperseded);

        var uncalibrated = For(FX2()).WeComPunch("08:37", In, Invalid).WeComPunch("17:29", Out, None).Run();
        uncalibrated.Segments[0].CheckInUtc.ShouldBe(Utc("08:37"));
        uncalibrated.Warnings.ShouldNotContain(w => w.Code == WarningCodes.CalibrationSuperseded);
    }

    [Fact]
    public void On_A_Four_Punch_Shift_A_Superseded_Midday_Punch_No_Longer_Closes_The_Morning()
    {
        // 校准了 08:00 上班、13:20 上班、17:30 下班；13:02 上班与 17:59 下班标失效。上午段没人校准下班卡，缺卡
        var r = For(FX4())
            .WeComPunch("08:00", In, Calibrated).WeComPunch("13:02", In, Invalid).WeComPunch("13:20", In, Calibrated)
            .WeComPunch("17:30", Out, Calibrated).WeComPunch("17:59", Out, Invalid).Run();

        r.Segments[0].CheckOutUtc.ShouldBeNull();
        r.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.MissingCheckOut);
        r.Segments[1].CheckOutUtc.ShouldBe(Utc("17:30"));
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.CalibrationSuperseded);
    }

    [Fact]
    public void An_Approved_Makeup_That_WeCom_Marked_Invalid_Is_Superseded_Too()
    {
        // 企微把已通过补卡合进明细又因校准标失效：以校准为准，不当出卡，也不算加班补卡
        var r = For(FX2()).WeComPunch("08:00", In, None).WeComPunch("17:30", Out, Calibrated).WeComPunch("21:00", Out, Invalid)
            .Makeup("21:00").Run();

        r.Segments[0].CheckOutUtc.ShouldBe(Utc("17:30"));
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.CalibrationSuperseded);
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.OvertimeMakeup);
    }
}
