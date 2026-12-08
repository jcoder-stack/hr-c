using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>企微「按天」的假别起步按天配：至少半天时碰到的半天按那个半天的实际班内时长整段计，至少一天时整天计；
/// HR 在假勤对比里选了以企微为准的单，落在一天内就按企微时长计，封顶到当天没被占的班内时间。
/// FX4 是 08:00–11:50、13:20–17:30 两段：上午半天 230、下午半天 250，工时 480。</summary>
public class AttendanceCalculator_LeaveUnit_Tests
{
    private static readonly LeaveRule HalfDayRule = DayUnit(1);
    private static LeaveRule DayUnit(int minimumHalfDays) => new(new DurationPolicy(0, 0, RoundingMode.Up, true, HalfDayUnit: true, MinimumHalfDays: minimumHalfDays), LeaveDurationBasis.ScheduledWorkdays);
    private static readonly LeaveRule MinimumOnlyRule = new(new DurationPolicy(60, 0, RoundingMode.Up, true), LeaveDurationBasis.ScheduledWorkdays);

    private static CalculationScenario Scenario(LeaveType type, LeaveRule rule) => For(FX4()).Ladder(null, null, null, null).Rule(type, rule);

    [Theory]
    [InlineData("14:00", "16:00", 120, 250)]
    [InlineData("09:00", "10:00", 60, 230)]
    // 跨了上下午就是一整天：多出的分钟从当天空着的班内时间里抬
    [InlineData("08:00", "13:50", 260, 480)]
    public void Day_Unit_Leave_Counts_The_Halves_It_Touches(string from, string to, int raw, int effective)
    {
        var a = Scenario(LeaveType.Sick, HalfDayRule).Leave(from, to, LeaveType.Sick).Punches("08:00", "17:30").Run().AppliedRequests.ShouldHaveSingleItem();

        (a.RawMinutes, a.EffectiveMinutes).ShouldBe((raw, effective));
        RequestAdjustment.Explain(a.RawMinutes, a.EffectiveMinutes, HalfDayRule.Duration)!.Reasons.ShouldBe(new[] { RequestAdjustmentReason.HalfDay });
    }

    // 起步 0 按实际；起步 1 天时这天请了就整天计，下午 1 小时也是 480
    [Theory]
    [InlineData(0, 120)]
    [InlineData(1, 250)]
    [InlineData(2, 480)]
    public void Day_Unit_Minimum_Is_Configured_In_Half_Days(int minimumHalfDays, int effective)
        => Scenario(LeaveType.Sick, DayUnit(minimumHalfDays)).Leave("14:00", "16:00", LeaveType.Sick).Punches("08:00", "17:30").Run()
            .AppliedRequests.Single().EffectiveMinutes.ShouldBe(effective);

    // 起步 1 天时补到下班：08:00–09:00 请假后整天都是请假时段，下午不来也不算旷工
    [Fact]
    public void Day_Minimum_Of_One_Day_Covers_The_Rest_Of_The_Day()
        => Scenario(LeaveType.Sick, DayUnit(2)).Leave("08:00", "09:00", LeaveType.Sick).Run().Figures.AbsentMinutes.ShouldBe(0);

    // 按上下午申请的就是那个半天的班段：下午比工时一半长也只是下午那段，不会被算成一整天
    [Theory]
    [InlineData(DayPart.Morning, 230)]
    [InlineData(DayPart.Afternoon, 250)]
    public void Day_Unit_Half_Day_Request_Counts_Its_Own_Segment(DayPart part, int minutes)
    {
        var a = Scenario(LeaveType.Sick, HalfDayRule).LeaveHalfDay(part, LeaveType.Sick).Punches("08:00", "17:30").Run().AppliedRequests.ShouldHaveSingleItem();

        (a.RawMinutes, a.EffectiveMinutes).ShouldBe((minutes, minutes));
    }

    // 08:00–09:00 按整个上午计，补到 11:50 为止，不补进下午：13:20 到岗不算迟到，13:21 迟到 1 分钟
    [Theory]
    [InlineData("13:20", 0)]
    [InlineData("13:21", 1)]
    public void Raised_Part_Of_Day_Unit_Leave_Counts_As_Leave_Time(string checkIn, int late)
        => Scenario(LeaveType.Sick, HalfDayRule).Leave("08:00", "09:00", LeaveType.Sick).Punches(checkIn, "17:30").Run().Figures.LateMinutes.ShouldBe(late);

    [Fact]
    public void Day_Unit_Raise_Limited_By_Free_Shift_Time()
    {
        var r = Scenario(LeaveType.Sick, HalfDayRule).Leave("08:00", "09:00", LeaveType.Sick).Outing("09:00", "17:30").Run();

        r.AppliedRequests.ShouldContain(a => a.Kind == AppliedRequestKind.Leave && a.EffectiveMinutes == 60);
    }

    [Theory]
    // 企微比系统小也按企微：09:00–11:00 企微记 1.5 小时
    [InlineData("09:00", "11:00", 1.5, "08:00,09:00,11:00,11:50,13:20,17:30", 90)]
    // 16:30–18:30 企微 2 小时，班内只有 16:30–17:30 没被工时占：封顶 60，与系统相同，同一段时间不记两遍
    [InlineData("16:30", "18:30", 2, "08:00,11:50,13:20,16:30", 60)]
    // 下午缺下班卡、没配旷工折算：13:20 之后的班内时间没被任何一项占，企微 2 小时照计
    [InlineData("16:30", "18:30", 2, "08:00,11:50,13:20", 120)]
    public void Stated_Chosen_Counts_The_WeCom_Duration_Within_Free_Time(string from, string to, decimal stated, string punches, int effective)
    {
        var r = Scenario(LeaveType.Personal, MinimumOnlyRule).Leave(from, to, statedHours: stated).Punches(punches.Split(',')).StatedChosen().Run();
        var a = r.AppliedRequests.ShouldHaveSingleItem();

        (a.EffectiveMinutes, a.StatedPreferred, r.Figures.LeaveMinutes).ShouldBe((effective, true, effective));
    }

    // 企微时长比系统多出的部分盖住当天的旷工、迟到、早退：HR 认了企微的 8 小时，单据没写到的那截不再罚
    [Theory]
    // 08:00–17:00 全天没卡：系统 450 + 旷工 30，企微 8 小时
    [InlineData("08:00", "17:00", 8, "", 480, 0, 0, 0)]
    // 上午请假企微 4 小时，13:30 才到：系统 230 + 迟到 10
    [InlineData("08:00", "11:50", 4, "13:30,17:30", 240, 0, 0, 0)]
    // 下午 14:00–17:30 请假企微 3.5 小时，上午 11:40 走：系统 210 + 早退 10，企微只多 0 分，早退照罚
    [InlineData("14:00", "17:30", 3.5, "08:00,11:40,13:20,14:00", 210, 0, 0, 10)]
    public void Stated_Chosen_Covers_Absence_Lateness_And_Early_Leave(string from, string to, decimal stated, string punches, int leave, int absent, int late, int early)
    {
        var r = Scenario(LeaveType.Personal, MinimumOnlyRule).Leave(from, to, statedHours: stated)
            .Punches(punches.Length == 0 ? System.Array.Empty<string>() : punches.Split(',')).StatedChosen().Run();

        (r.Figures.LeaveMinutes, r.Figures.AbsentMinutes, r.Figures.LateMinutes, r.Figures.EarlyLeaveMinutes).ShouldBe((leave, absent, late, early));
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.Absent).ShouldBe(absent > 0);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.Late).ShouldBe(late > 0);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.EarlyLeave).ShouldBe(early > 0);
    }

    // 假勤对比要两边对照：计入的是企微时长，系统本来算的分钟另记，折算原因是 HR 选了企微
    [Fact]
    public void Stated_Chosen_Keeps_The_System_Minutes_For_Comparison()
    {
        var a = Scenario(LeaveType.Personal, MinimumOnlyRule).Leave("16:30", "18:30", statedHours: 2).Punches("08:00", "11:50", "13:20").StatedChosen().Run().AppliedRequests.Single();

        (a.EffectiveMinutes, a.SystemMinutes).ShouldBe((120, 60));
        RequestAdjustment.Explain(a.RawMinutes, a.EffectiveMinutes, MinimumOnlyRule.Duration, statedPreferred: true)!.Reasons.ShouldBe(new[] { RequestAdjustmentReason.StatedChosen });
    }

    [Fact]
    public void Stated_Duration_Ignored_Unless_Chosen()
        => Scenario(LeaveType.Personal, MinimumOnlyRule).Leave("16:30", "18:30", statedHours: 2).Run().AppliedRequests.Single().EffectiveMinutes.ShouldBe(60);

    [Fact]
    public void Stated_Chosen_Ignored_For_Leave_Spanning_Days()
    {
        var r = Scenario(LeaveType.Personal, MinimumOnlyRule).LeaveHourly(Utc("16:30"), Utc("1.09:00"), statedHours: 10).StatedChosen().Run();

        r.AppliedRequests.Single().StatedPreferred.ShouldBeFalse();
    }
}
