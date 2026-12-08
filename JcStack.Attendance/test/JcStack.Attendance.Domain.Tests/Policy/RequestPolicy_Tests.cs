using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class RequestPolicy_Tests
{
    [Theory]
    [InlineData(RequestKind.Leave, null)]
    [InlineData(RequestKind.Outing, LeaveType.Personal)]
    [InlineData(RequestKind.BusinessTrip, LeaveType.Annual)]
    public void Should_Reject_Mismatched_Kind_And_LeaveType(RequestKind kind, LeaveType? leaveType)
    {
        Should.Throw<BusinessException>(() => new RequestPolicy(Guid.NewGuid(), null, kind, leaveType, LeaveDurationBasis.ScheduledWorkdays, 0, 0, RoundingMode.Up, false))
            .Code.ShouldBe(AttendanceErrorCodes.RequestPolicyInvalid);
    }

    // 按天计量对应企微假别的设置，外出、出差没有
    [Theory]
    [InlineData(RequestKind.Outing)]
    [InlineData(RequestKind.BusinessTrip)]
    public void Should_Reject_Day_Unit_On_Outing_And_Trip(RequestKind kind)
    {
        Should.Throw<BusinessException>(() => new RequestPolicy(Guid.NewGuid(), null, kind, null, LeaveDurationBasis.ScheduledWorkdays, 0, 0, RoundingMode.Up, false, DurationUnit.Days))
            .Code.ShouldBe(AttendanceErrorCodes.RequestPolicyInvalid);
    }

    [Theory]
    [InlineData(DurationUnit.Hours, 1)]
    [InlineData(DurationUnit.Days, 3)]
    public void Should_Reject_Day_Minimum_Outside_Day_Unit_Or_Range(DurationUnit unit, int minimumHalfDays)
    {
        Should.Throw<BusinessException>(() => new RequestPolicy(Guid.NewGuid(), null, RequestKind.Leave, LeaveType.Sick, LeaveDurationBasis.ScheduledWorkdays, 0, 0, RoundingMode.Up, false, unit, minimumHalfDays))
            .Code.ShouldBe(AttendanceErrorCodes.RequestPolicyInvalid);
    }

    // 按天时分钟起步不生效，留着旧值会被当成还在管用
    [Fact]
    public void Day_Unit_Clears_Minute_Minimum_And_Rounding()
    {
        var p = new RequestPolicy(Guid.NewGuid(), null, RequestKind.Leave, LeaveType.Sick, LeaveDurationBasis.ScheduledWorkdays, 60, 30, RoundingMode.Up, true, DurationUnit.Days, 1);

        (p.MinimumMinutes, p.RoundingMinutes, p.MinimumHalfDays).ShouldBe((0, 0, 1));
    }
}
