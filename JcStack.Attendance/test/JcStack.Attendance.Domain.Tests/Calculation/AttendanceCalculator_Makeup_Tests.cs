using System;
using System.Linq;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_Makeup_Tests
{
    [Theory]
    [InlineData(ImportedRequestStatus.Revoked)]   // 企微撤销了补卡，打卡明细里却还留着那张 17:30
    [InlineData(ImportedRequestStatus.Rejected)]
    [InlineData(ImportedRequestStatus.Pending)]
    public void A_Punch_At_The_Minute_Of_An_Unapproved_Makeup_Is_Not_Counted(ImportedRequestStatus status)
    {
        var r = For(FX2()).Punches("08:00", "17:30").Makeup("17:30", status).Run();

        r.Figures.PunchCount.ShouldBe(1);
        r.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.MissingCheckOut);
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.MakeupNotApproved);
    }

    [Theory]
    [InlineData(ImportedRequestStatus.Revoked)]
    [InlineData(ImportedRequestStatus.Rejected)]
    [InlineData(ImportedRequestStatus.Pending)]
    public void A_Calibrated_Punch_At_The_Minute_Of_An_Unapproved_Makeup_Still_Counts(ImportedRequestStatus status)
    {
        // `emp16` 2026-10-20 的形态：补卡还在审批，管理员把 14:33 的下班卡校准成 17:30，原卡标失效
        var r = For(FX2()).WeComPunch("08:00", PunchType.CheckIn, WeComPunchMark.None)
            .WeComPunch("14:33", PunchType.CheckOut, WeComPunchMark.Invalid)
            .WeComPunch("17:30", PunchType.CheckOut, WeComPunchMark.Calibrated)
            .Makeup("17:30", status).Run();

        r.Segments[^1].CheckOutUtc.ShouldBe(Utc("17:30"));
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Figures.EarlyLeaveMinutes.ShouldBe(0);
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.MakeupNotApproved);
    }

    [Fact]
    public void A_Resubmitted_Makeup_And_Punches_At_Other_Minutes_Are_Untouched()
    {
        var resubmitted = For(FX2()).Punches("08:00", "17:30").Makeup("17:30", ImportedRequestStatus.Revoked).Makeup("17:30").Run();
        resubmitted.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        resubmitted.Warnings.ShouldNotContain(w => w.Code == WarningCodes.MakeupNotApproved);

        var otherMinute = For(FX2()).Punches("08:00", "17:31").Makeup("17:30", ImportedRequestStatus.Revoked).Run();
        otherMinute.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        otherMinute.Warnings.ShouldNotContain(w => w.Code == WarningCodes.MakeupNotApproved);
    }

    public static TheoryData<string, Func<DayResult>, string, bool> Checkouts => new()
    {
        // 真卡 17:59 已过班次末，21:00 的补卡不当出卡
        { "fixed-real-checkout-meets-shift", () => For(FX4()).Punches("08:00", "11:50", "13:20", "17:59", "21:00").Makeup("21:00").Run(), "17:59", true },
        // 08:30 到、应下班 18:00：真卡 18:05 已满足，20:00 的补卡记加班
        { "flexible-measured-from-arrival", () => For(FLR()).Punches("08:30", "18:05", "20:00").Makeup("20:00").Run(), "18:05", true },
        // 只有上班真卡，21:20 的补卡就是下班卡
        { "flexible-without-real-checkout", () => For(FLR()).Punches("08:41", "21:20").Makeup("21:20").Run(), "21:20", false },
        { "fixed-after-early-real-checkout", () => For(FX2()).Punches("08:00", "17:00", "20:00").Makeup("20:00").Run(), "20:00", false },
        { "makeup-before-satisfying-real-checkout", () => For(FX2()).Punches("08:00", "17:30", "21:20").Makeup("17:30").Run(), "21:20", false },
    };

    [Theory]
    [MemberData(nameof(Checkouts))]
    public void A_Makeup_Is_The_Checkout_Only_When_The_Real_Punches_Fall_Short(string _, Func<DayResult> run, string checkout, bool overtimeMakeup)
    {
        var r = run();
        r.Segments[^1].CheckOutUtc.ShouldBe(Utc(checkout));
        r.Figures.EarlyLeaveMinutes.ShouldBe(0);
        r.Warnings.Any(w => w.Code == WarningCodes.OvertimeMakeup).ShouldBe(overtimeMakeup);
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.UnusedPunches && overtimeMakeup);
    }

    [Fact]
    public void A_Makeup_On_A_Rest_Day_Is_Recorded_As_An_Overtime_Punch()
    {
        var r = For(FX2()).AsKind(DayKind.RestDay).Punches("10:00", "22:17").Makeup("10:00").Run();

        r.Warnings.ShouldContain(w => w.Code == WarningCodes.OvertimeMakeup);
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

    [Fact]
    public void On_A_Free_Shift_A_Makeup_Counts_Only_When_The_Real_Punches_Fall_Short_Of_A_Workday()
    {
        // 真卡 08:00–17:00 已满 480 分钟，21:00 的补卡当加班打卡，不当出卡
        var full = For(FREE()).Punches("08:00", "17:00", "21:00").Makeup("21:00").Run();
        full.Segments.Single().CheckOutUtc.ShouldBe(Utc("17:00"));
        full.Warnings.ShouldContain(w => w.Code == WarningCodes.OvertimeMakeup);

        // 真卡 08:00–12:00 只有 240 分钟，21:00 的补卡就是出卡（正班封顶到 480）
        var shortDay = For(FREE()).Punches("08:00", "12:00", "21:00").Makeup("21:00").Run();
        shortDay.Segments.Single().CheckOutUtc.ShouldBe(Utc("21:00"));
        shortDay.Figures.TotalWorkMinutes.ShouldBe(480);
        shortDay.Warnings.ShouldNotContain(w => w.Code == WarningCodes.OvertimeMakeup);
    }

}
