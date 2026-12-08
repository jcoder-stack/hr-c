using System;
using System.Collections.Generic;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class ExpiredMakeupFilter_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 8, 30);
    private static readonly DateTime Cutoff = new(2026, 9, 4, 0, 0, 0, DateTimeKind.Utc);

    private static MakeupRequest Makeup(DateTime punchTimeUtc, DateTime? submittedAtUtc, DateTime? completedAtUtc = null)
    {
        var m = new MakeupRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null)
            .SetDetails(Day, PunchType.CheckOut, "下班-未打卡", punchTimeUtc);
        m.SetApprovalInfo(submittedAtUtc, completedAtUtc, null, null);
        return m;
    }

    private static PunchRecord Punch(DateTime punchTimeUtc, PunchSource source)
        => new(Guid.NewGuid(), null, Emp, punchTimeUtc, source, PunchKind.Normal, Guid.NewGuid().ToString("N"), null, null);

    private static Func<DateOnly, DateTime?> CutoffFor(DateTime? cutoff) => _ => cutoff;

    [Fact]
    public void Submitted_Before_Cutoff_Counts_Even_When_Approved_After_It()
    {
        // 员工按时提交，审批拖过截止不该算到员工头上
        var punchTime = new DateTime(2026, 8, 30, 9, 30, 0, DateTimeKind.Utc);
        var makeup = Makeup(punchTime, Cutoff.AddMinutes(-1), Cutoff.AddDays(1));
        var punch = Punch(punchTime, PunchSource.Makeup);

        var excluded = ExpiredMakeupFilter.Resolve(new[] { makeup }, new[] { punch }, CutoffFor(Cutoff));

        excluded.ShouldBeEmpty();
    }

    [Fact]
    public void Submitted_After_Cutoff_Excludes_Both_Makeup_And_WeCom_Punches_In_The_Same_Minute_But_Not_Other_Minutes()
    {
        var punchTime = new DateTime(2026, 8, 30, 9, 30, 0, DateTimeKind.Utc);
        var makeup = Makeup(punchTime, Cutoff.AddMinutes(1), Cutoff.AddMinutes(2));
        var sameMinuteMakeupPunch = Punch(punchTime, PunchSource.Makeup);
        var sameMinuteWeComPunch = Punch(punchTime.AddSeconds(20), PunchSource.WeCom);
        var otherMinutePunch = Punch(punchTime.AddMinutes(1), PunchSource.WeCom);

        var excluded = ExpiredMakeupFilter.Resolve(new[] { makeup }, new[] { sameMinuteMakeupPunch, sameMinuteWeComPunch, otherMinutePunch }, CutoffFor(Cutoff));

        excluded.ShouldContain(sameMinuteMakeupPunch.Id);
        excluded.ShouldContain(sameMinuteWeComPunch.Id);
        excluded.ShouldNotContain(otherMinutePunch.Id);
    }

    [Fact]
    public void Missing_SubmittedAtUtc_Is_Not_Excluded()
    {
        var punchTime = new DateTime(2026, 8, 30, 9, 30, 0, DateTimeKind.Utc);
        var makeup = Makeup(punchTime, null, Cutoff.AddDays(1));
        var punch = Punch(punchTime, PunchSource.Makeup);

        var excluded = ExpiredMakeupFilter.Resolve(new[] { makeup }, new[] { punch }, CutoffFor(Cutoff));

        excluded.ShouldBeEmpty();
    }
}
