using System;
using System.Collections.Generic;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class SuspectedRehireDetector_Tests
{
    private static readonly DateOnly Roster = new(2026, 9, 23);
    private static readonly DateOnly Left = new(2026, 9, 10);

    private static Employee Leaver(DateOnly? hire, DateOnly? seenInRoster)
    {
        var e = new Employee(Guid.NewGuid(), null, "某人");
        e.CorrectHireDate(hire);
        e.Terminate(Left);
        if (seenInRoster is { } seen) e.MarkSeenInRoster(seen);
        return e;
    }

    private static PunchRow Row(string name, DateOnly date, TimeSpan? time)
        => new(1, "u1", name, null, null, "上班", date, time, false, null);

    public static IEnumerable<object?[]> Cases()
    {
        var punched = Row("某人", new DateOnly(2026, 9, 18), new TimeSpan(8, 30, 0));
        // 企微显示在职、有打卡、系统离职、在最近一次花名册、入职不晚于离职：提示
        yield return new object?[] { "all conditions", new[] { punched }, Leaver(new DateOnly(2025, 3, 1), Roster), true };
        // 企微在姓名上标了已离职：两边一致，不提示
        yield return new object?[] { "marked left in WeCom", new[] { Row("某人（已离职）", new DateOnly(2026, 9, 18), new TimeSpan(8, 30, 0)) }, Leaver(new DateOnly(2025, 3, 1), Roster), false };
        // 只有「未打卡」行，没有真实打卡
        yield return new object?[] { "no real punch", new[] { Row("某人", new DateOnly(2026, 9, 18), null) }, Leaver(new DateOnly(2025, 3, 1), Roster), false };
        // 不在最近一次花名册里
        yield return new object?[] { "not in latest roster", new[] { punched }, Leaver(new DateOnly(2025, 3, 1), new DateOnly(2026, 9, 1)), false };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Flags_Only_A_Leaver_WeCom_Still_Shows_As_Punching_And_On_The_Latest_Roster(string _, PunchRow[] rows, Employee employee, bool expected)
    {
        var found = SuspectedRehireDetector.Find(rows, new Dictionary<string, Employee> { ["u1"] = employee }, Roster);

        if (!expected) { found.ShouldBeEmpty(); return; }
        var hit = found.ShouldHaveSingleItem();
        hit.Account.ShouldBe("u1");
        hit.LeaveDate.ShouldBe(Left);
        hit.LastPunchDate.ShouldBe(new DateOnly(2026, 9, 18));
    }
}
