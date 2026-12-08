using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

public class RosterPresence_Tests
{
    [Fact]
    public void Employee_Last_Seen_In_A_Later_Month_Counts_As_On_The_Earlier_Roster_And_Has_No_Raw_Name_There()
    {
        var e = new Employee(Guid.NewGuid(), null, "E").MarkOnRosterMonth(new DateOnly(2026, 8, 1))
            .SetRosterProfile("990101", null, null, null, "考勤组X");
        RosterPresence.IsOnRoster(e, new DateOnly(2026, 7, 15)).ShouldBeTrue();
        RosterPresence.RawGroupName(e, new DateOnly(2026, 7, 1)).ShouldBeNull();
        RosterPresence.RawGroupName(e, new DateOnly(2026, 8, 20)).ShouldBe("考勤组X");
        RosterPresence.IsOnRoster(new Employee(Guid.NewGuid(), null, "从未在册"), new DateOnly(2026, 8, 1)).ShouldBeFalse();
    }
}
