using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class AttendanceCreditRules_Tests
{
    private static IReadOnlySet<LeaveType> Set(params LeaveType[] types) => types.ToHashSet();

    [Theory]
    [InlineData(null, LeaveType.Bereavement, true)]
    [InlineData(PayType.Monthly, LeaveType.Bereavement, true)]
    [InlineData(PayType.GeneralHourly, LeaveType.Bereavement, false)]
    [InlineData(PayType.GeneralHourly, LeaveType.Annual, true)]
    [InlineData(PayType.Hourly, LeaveType.Annual, false)]
    [InlineData(PayType.Piece, LeaveType.Marriage, true)]
    public void For_picks_the_leave_types_of_the_pay_type(PayType? payType, LeaveType leave, bool credited)
    {
        var rules = new AttendanceCreditRules(true,
            Monthly: Set(LeaveType.Annual, LeaveType.Bereavement), GeneralHourly: Set(LeaveType.Annual, LeaveType.WorkInjury),
            Hourly: Set(LeaveType.WorkInjury), Piece: Set(LeaveType.Annual, LeaveType.Marriage), GeneralHourlyWeekday: Set(LeaveType.Annual));
        var rule = rules.For(payType);
        rule.PublicHolidays.ShouldBeTrue();
        rule.LeaveTypes.Contains(leave).ShouldBe(credited);
    }

    // 只有普工计时的周一至五另有一套，其余方式周一至五与整月同一套
    [Theory]
    [InlineData(PayType.GeneralHourly, LeaveType.WorkInjury, false)]
    [InlineData(PayType.Hourly, LeaveType.WorkInjury, true)]
    [InlineData(PayType.Piece, LeaveType.Marriage, true)]
    public void Weekday_leave_types_differ_only_for_general_hourly(PayType payType, LeaveType leave, bool credited)
    {
        var rules = new AttendanceCreditRules(true, Set(), GeneralHourly: Set(LeaveType.Annual, LeaveType.WorkInjury),
            Hourly: Set(LeaveType.WorkInjury), Piece: Set(LeaveType.Marriage), GeneralHourlyWeekday: Set(LeaveType.Annual));
        var rule = rules.For(payType);
        (rule.WeekdayLeaveTypes ?? rule.LeaveTypes).Contains(leave).ShouldBe(credited);
    }
}
