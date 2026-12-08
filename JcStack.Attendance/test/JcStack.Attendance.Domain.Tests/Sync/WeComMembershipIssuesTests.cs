using System;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComMembershipIssuesTests
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    // 发现时刻 UTC 10/10 20:00 是本地 10/11 04:00，发现日按本地算
    private static readonly DateTime SeenAt = new(2026, 10, 1, 1, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime MissingAt = new(2026, 10, 10, 20, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly DetectedOn = new(2026, 10, 11);

    private static Employee Employed(DateOnly? leaveDate)
    {
        var employee = new Employee(Guid.NewGuid(), null, "E").CorrectHireDate(new DateOnly(2026, 1, 1));
        return leaveDate is { } leave ? employee.Terminate(leave) : employee;
    }

    private static WeComMemberPresence Presence(bool missing, bool reappeared = false)
    {
        var presence = new WeComMemberPresence(Guid.NewGuid(), null, "u001", SeenAt);
        if (missing) presence.Missing(MissingAt);
        if (reappeared) presence.Seen(MissingAt.AddDays(2));
        return presence;
    }

    [Theory]
    [InlineData(null, true)]    // 没登记离职：仍在职
    [InlineData(-1, false)]     // 离职日期早于发现日
    [InlineData(0, false)]      // 离职日期就是发现日：当天已离职，不报
    [InlineData(1, true)]       // 离职日期晚于发现日
    public void Deleted_account_is_reported_only_while_the_employee_is_still_employed_after_the_detection_day(int? leaveOffsetDays, bool expected)
    {
        var employee = Employed(leaveOffsetDays is { } offset ? DetectedOn.AddDays(offset) : null);

        WeComMembershipIssues.IsDeletedWhileEmployed(employee, Presence(missing: true), Shanghai).ShouldBe(expected);
    }

    [Theory]
    [InlineData(false, false)]  // 一直在通讯录里
    [InlineData(true, true)]    // 不见了
    public void Deleted_account_requires_a_missing_mark(bool missing, bool expected)
        => WeComMembershipIssues.IsDeletedWhileEmployed(Employed(null), Presence(missing), Shanghai).ShouldBe(expected);

    [Fact]
    public void Account_that_reappeared_is_no_longer_reported()
        => WeComMembershipIssues.IsDeletedWhileEmployed(Employed(null), Presence(missing: true, reappeared: true), Shanghai).ShouldBeFalse();

    [Fact]
    public void Account_without_any_presence_record_is_not_a_deletion()
        => WeComMembershipIssues.IsDeletedWhileEmployed(Employed(null), null, Shanghai).ShouldBeFalse();

    // 同步从本地 10/01 开始
    private static readonly DateOnly SyncStart = new(2026, 10, 1);

    [Theory]
    [InlineData(false, null, true)]    // 同步跑过，仍在职，这个账号从没出现
    [InlineData(false, -1, false)]     // 同步开始前一天离职：账号早被企微删了
    [InlineData(false, 0, true)]       // 同步开始当天离职：还在企微里待过，算
    [InlineData(false, 5, true)]       // 同步开始后才离职
    [InlineData(true, null, false)]    // 出现过
    public void Account_is_never_seen_only_for_staff_employed_since_the_sync_began(bool hasPresence, int? leaveOffsetDays, bool expected)
    {
        var employee = Employed(leaveOffsetDays is { } offset ? SyncStart.AddDays(offset) : null);

        WeComMembershipIssues.IsNeverSeen(employee, hasPresence ? Presence(missing: false) : null, SyncStart).ShouldBe(expected);
    }

    [Fact]
    public void Account_is_never_seen_is_unjudgeable_before_the_sync_has_started()
        => WeComMembershipIssues.IsNeverSeen(Employed(null), null, null).ShouldBeFalse();
}
