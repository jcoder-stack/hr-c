using System;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>一线工作台：文员加班行作为加班核对的依据，核对过的天不再算一线对账的加班差异；催补假单名单的判定。</summary>
public class FrontlineWorkbench_Tests
{
    private static FrontlineOurDay Weekday(decimal overtime, OvertimeDecisionBasis? basis = null)
        => new(DayKind.ScheduledWorkday, 8m, Array.Empty<LeaveType>(), 0, false, overtime, OvertimeCounted: true, RegularMinutes: 480, OvertimeBasis: basis);

    // 加班核对定过（任何依据）的天，加班以核对为准，文员加班行对不上也不再列为差异
    [Theory]
    [InlineData(null, FrontlineDayIssue.Overtime)]
    [InlineData(OvertimeDecisionBasis.System, FrontlineDayIssue.None)]
    [InlineData(OvertimeDecisionBasis.Application, FrontlineDayIssue.None)]
    public void Overtime_decided_in_review_is_no_longer_a_clerk_difference(OvertimeDecisionBasis? basis, FrontlineDayIssue expected)
    {
        FrontlineComparer.Issues(FrontlineCell.Parse("8"), Weekday(2m, basis), 3m, FrontlineCompareItems.Default).ShouldBe(expected);
    }

    // 以文员为准取的数与逐日比对同一个口径；周六整天记加班时是两行之和，不统计加班的天没有
    [Theory]
    [InlineData("8", 3.0, false, true, 3.0)]
    [InlineData("8", 2.0, true, true, 10.0)]
    [InlineData("8", 3.0, false, false, null)]
    public void Clerk_overtime_follows_the_comparison_reading(string text, double row, bool wholeDay, bool counted, double? expected)
    {
        var day = new FrontlineOurDay(DayKind.ScheduledWorkday, wholeDay ? 0m : 8m, Array.Empty<LeaveType>(), 0, false, 0m, OvertimeCounted: counted, RegularMinutes: 480,
            WholeDayOvertime: wholeDay);
        FrontlineComparer.ClerkOvertime(FrontlineCell.Parse(text), (decimal)row, day).ShouldBe(expected.HasValue ? (decimal)expected.Value : null);
    }

    // 只有文员记了请假、系统一点请假都没有的天要催补假单；系统有假单只是时长或假别不同的不催
    [Theory]
    [InlineData(FrontlineDayIssue.LeaveDuration, 0, true)]
    [InlineData(FrontlineDayIssue.OtherLeave, 0, true)]
    [InlineData(FrontlineDayIssue.LeaveDuration, 240, false)]
    [InlineData(FrontlineDayIssue.PersonalLeave, 480, false)]
    [InlineData(FrontlineDayIssue.Hours, 0, false)]
    public void Leave_chase_lists_days_without_any_leave_request(FrontlineDayIssue issues, int systemLeaveMinutes, bool expected)
    {
        FrontlineLeaveChase.Missing(issues, systemLeaveMinutes).ShouldBe(expected);
    }
}
