using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using NSubstitute;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction;

/// <summary>假勤对比里 HR 的选择：只认选择时的企微时长，企微改了时长就不再适用；同一张单后选的覆盖先选的。</summary>
public class LeaveDurationChoice_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 9, 4);

    private static LeaveRequest Leave(decimal statedHours) => new LeaveRequest(Guid.NewGuid(), null, Emp, "SP-1", null)
        .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, Day, Day, null, null,
            new DateTime(2026, 9, 4, 8, 30, 0, DateTimeKind.Utc), new DateTime(2026, 9, 4, 10, 30, 0, DateTimeKind.Utc), $"{statedHours}小时", statedHours, DurationUnit.Hours);

    private static AttendanceCorrection Choice(LeaveDurationSide side, decimal statedHours, int minutesLater)
    {
        var c = new AttendanceCorrection(Guid.NewGuid(), null, Emp, Day, Day, new LeaveDurationPayload("SP-1", side, statedHours, DurationUnit.Hours), "假勤对比：选一边");
        typeof(AttendanceCorrection).GetProperty(nameof(AttendanceCorrection.CreationTime))!.SetValue(c, new DateTime(2026, 10, 1).AddMinutes(minutesLater));
        return c;
    }

    private static async Task<IReadOnlySet<Guid>?> ChosenAsync(LeaveRequest leave, params AttendanceCorrection[] choices)
        => (await new CorrectionEffectResolver(Substitute.For<IPunchRecordRepository>()).ResolveAsync(Emp, choices)).StatedChosenLeaveIds(new[] { leave });

    [Theory]
    [InlineData(2, true)]
    // 企微之后把时长改成 2.5 小时：选择不再适用，按系统算
    [InlineData(2.5, false)]
    public async Task Stated_Choice_Applies_Only_While_The_WeCom_Duration_Is_Unchanged(decimal currentHours, bool applies)
    {
        var leave = Leave(currentHours);

        ((await ChosenAsync(leave, Choice(LeaveDurationSide.Stated, 2, 0)))?.Contains(leave.Id) == true).ShouldBe(applies);
    }

    [Fact]
    public async Task Later_Choice_Overrides_The_Earlier_One()
    {
        var leave = Leave(2);

        (await ChosenAsync(leave, Choice(LeaveDurationSide.Stated, 2, 0), Choice(LeaveDurationSide.System, 2, 5))).ShouldBeNull();
        (await ChosenAsync(leave, Choice(LeaveDurationSide.System, 2, 0), Choice(LeaveDurationSide.Stated, 2, 5)))!.ShouldContain(leave.Id);
    }
}
