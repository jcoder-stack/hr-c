using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class IssueStatusResolver_Tests
{
    private static readonly DateOnly Day = new(2026, 8, 3);
    private static readonly DateTime WindowEnd = new(2026, 8, 3, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = WindowEnd.AddDays(30);

    private static AttendanceGroup Group(int? deadlineHours) => new(Guid.NewGuid(), null, "G", "G",
        WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Sunday }), Rules, deadlineHours);

    private static readonly OvertimeRule[] Rules =
    {
        new(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
        new(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
        new(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
    };

    private static (DateTime Deadline, IssueStatus Status) Resolve(AttendanceGroup? group, DateTime? cutoff = null)
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, Guid.NewGuid(), Day);
        var schedule = new EmployeeDaySchedule(Guid.NewGuid(), null, day.EmployeeId, Day,
            new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), Guid.NewGuid(), AssignmentSource.Manual,
                ScheduleDecidedBy.Pattern, WindowEnd.AddHours(-12), WindowEnd));
        return IssueStatusResolver.Resolve(day, schedule, group, cutoff, Now);
    }

    /// <param name="deadlineHours">考勤组补卡时限；null 即未设，-1 表示当天没有考勤组。</param>
    /// <param name="cutoffDays">补卡受理截止相对归属窗口结束的天数；null 即未设。</param>
    /// <param name="deadlineHoursAfterWindow">期望的截止相对归属窗口结束的小时数；null 表示不断言截止。</param>
    [Theory]
    [InlineData(null, null, IssueStatus.Open, null)]          // 未设时限：一直可补
    [InlineData(-1, null, IssueStatus.Open, null)]            // 当天没有考勤组也不受时限约束
    [InlineData(24 * 7, null, IssueStatus.Expired, 24 * 7)]   // 7 天时限，已过 30 天
    [InlineData(24 * 60, null, IssueStatus.Open, 24 * 60)]    // 60 天时限，还没到
    [InlineData(0, null, IssueStatus.Expired, 0)]             // 0 小时：窗口一关就过期
    [InlineData(24 * 7, 1, IssueStatus.Expired, 24)]          // 更早的受理截止优先
    [InlineData(null, 1, IssueStatus.Expired, 24)]            // 组没设时限时由受理截止决定
    [InlineData(24 * 7, 60, IssueStatus.Expired, 24 * 7)]     // 更晚的受理截止让位给组的时限
    public void The_Earlier_Of_The_Group_Deadline_And_The_Acceptance_Cutoff_Governs(int? deadlineHours, int? cutoffDays, IssueStatus status, int? deadlineHoursAfterWindow)
    {
        var group = deadlineHours == -1 ? null : Group(deadlineHours);
        var result = Resolve(group, cutoffDays is { } days ? WindowEnd.AddDays(days) : null);

        result.Status.ShouldBe(status);
        if (deadlineHoursAfterWindow is { } hours) result.Deadline.ShouldBe(WindowEnd.AddHours(hours));
    }
}
