using System;
using System.Globalization;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Punch;

/// <summary>没排上班却打卡：卡按卡对归天，落在工作日窗口里的不列；休息日夜班零点后的卡列在休息日。时间按 UTC 写，不涉时区。</summary>
public class OffSchedulePunches_Tests
{
    private static readonly DateOnly Day0 = new(2026, 9, 6);

    /// <summary>"0/19:47/0"：第 0 天 19:47 的卡，所在卡对归第 0 天；归属写 - 为没配上对。</summary>
    private static OffSchedulePunch Punch(string spec)
    {
        var parts = spec.Split('/');
        return new OffSchedulePunch(At(parts[0], parts[1]), Day0.AddDays(int.Parse(parts[0])), parts[2] == "-" ? null : Day0.AddDays(int.Parse(parts[2])));
    }

    private static DateTime At(string dayOffset, string clock)
        => Day0.AddDays(int.Parse(dayOffset)).ToDateTime(TimeOnly.ParseExact(clock, "HH:mm", CultureInfo.InvariantCulture), DateTimeKind.Utc);

    /// <summary>"1/18:00-2/08:00"。</summary>
    private static (DateTime, DateTime) Window(string spec)
    {
        var ends = spec.Split('-').Select(e => e.Split('/')).ToArray();
        return (At(ends[0][0], ends[0][1]), At(ends[1][0], ends[1][1]));
    }

    [Theory]
    [InlineData("休息日接夜班：零点后的卡不在次日夜班窗口里，整串列在休息日", 0, false,
        "0/19:47/0 1/02:01/0 1/03:02/0 1/08:05/0", "1/18:00-2/08:00", "0/19:47 1/02:01 1/03:02 1/08:05")]
    [InlineData("休息日接白班：落进次日白班窗口的下班卡不列", 0, false,
        "0/19:47/0 1/02:01/0 1/03:02/0 1/08:05/0", "1/04:00-2/04:00", "0/19:47 1/02:01 1/03:02")]
    [InlineData("前一晚夜班的尾卡不算这天，这天自己的卡照列", 0, false,
        "0/08:05/-1 0/14:00/-", "", "0/14:00")]
    [InlineData("次日自己那对卡归次日，不并进这天", 0, false,
        "0/19:47/0 1/02:01/0 1/03:02/1 1/08:05/1", "", "0/19:47 1/02:01")]
    [InlineData("排的是工作日，整天不列", 0, true,
        "0/19:47/0 1/02:01/0", "", "")]
    [InlineData("次日休息日自己的卡列在次日", 1, false,
        "0/19:47/0 1/02:01/0 1/03:02/1 1/08:05/1", "", "1/03:02 1/08:05")]
    [InlineData("休息日夜班零点后漏打下班：没配上对的上班卡早于次日窗口，列在休息日", 0, false,
        "0/19:44/0 1/02:22/0 1/03:03/-", "1/18:00-2/14:00", "0/19:44 1/02:22 1/03:03")]
    [InlineData("休息日没上夜班：次日凌晨的游离卡不并进来", 0, false,
        "0/10:00/- 1/03:03/-", "1/18:00-2/14:00", "0/10:00")]
    [InlineData("没配上对的卡已进次日工作日窗口：归次日，不并进来", 0, false,
        "0/19:44/0 1/02:22/0 1/19:40/-", "1/18:00-2/14:00", "0/19:44 1/02:22")]
    [InlineData("次日不是工作日：没配上对的卡由次日自己列", 0, false,
        "0/19:44/0 1/02:22/0 1/03:03/-", "", "0/19:44 1/02:22")]
    public void Punches_Are_Listed_On_The_Day_Their_Pair_Belongs_To(string scenario, int dayOffset, bool workday, string punches, string windows, string expected)
    {
        var workdayWindows = windows.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Window).ToList();
        // 用例里的工作日窗口都是次日的
        var listed = OffSchedulePunches.Assign(Day0.AddDays(dayOffset), workday,
            punches.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Punch).ToList(),
            workdayWindows, workdayWindows.Count > 0 ? workdayWindows[0].Item1 : null);

        string.Join(" ", listed.Select(t => $"{t.Date.Subtract(Day0.ToDateTime(TimeOnly.MinValue)).Days}/{t:HH:mm}")).ShouldBe(expected, scenario);
    }
}
