using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class AttendanceGroupManager_Tests
{
    private static Shift ShiftWith(string code, TimeSpan? overtimeStart)
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, code, code, new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
        return shift.SetOvertimeStartTime(overtimeStart);
    }

    private static AttendanceGroup GroupOn(params Shift[] shifts)
    {
        var rules = new[]
        {
            new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
        };
        var pattern = WorkPattern.Cycle(shifts.Select(s => (Guid?)s.Id).Append(null).ToList(), new DateOnly(2026, 1, 5));
        return new AttendanceGroup(Guid.NewGuid(), null, "AG", "组", pattern, rules);
    }

    private static (AttendanceGroupManager Manager, IShiftRepository Shifts) Create(params Shift[] shifts)
    {
        var repo = Substitute.For<IShiftRepository>();
        repo.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(shifts.ToList());
        var manager = new AttendanceGroupManager(Substitute.For<IAttendanceGroupRepository>(), repo, Substitute.For<IHolidayCalendarRepository>());
        return (manager, repo);
    }

    [Fact]
    public async Task Enabling_Requires_Start_Time_On_Every_Pattern_Shift()
    {
        var configured = ShiftWith("OK", TimeSpan.FromHours(18));
        var missing = ShiftWith("MISSING", null);
        var group = GroupOn(configured, missing);
        group.SetOvertimeEnabled(true);

        var (manager, _) = Create(configured, missing);
        var ex = await Should.ThrowAsync<BusinessException>(() => manager.EnsureOvertimeReadyAsync(group));
        ex.Code.ShouldBe(AttendanceErrorCodes.OvertimeStartTimeMissing);
        ex.Data["ShiftCode"].ShouldBe("MISSING");

        var (okManager, _) = Create(configured);
        await okManager.EnsureOvertimeReadyAsync(GroupOn(configured).SetOvertimeEnabled(true));
    }

    [Fact]
    public async Task Disabled_Overtime_Does_Not_Query_Shifts()
    {
        var group = GroupOn(ShiftWith("MISSING", null));
        var (manager, repo) = Create();

        await manager.EnsureOvertimeReadyAsync(group);

        await repo.DidNotReceiveWithAnyArgs().GetListByIdsAsync(default!, default, default);
    }
}
