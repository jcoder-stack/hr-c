using System.Collections.Generic;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class HrReportCheckColumn_Tests
{
    private static readonly Dictionary<LeaveType, decimal> LeaveDays = new()
    {
        [LeaveType.Annual] = 1m, [LeaveType.Personal] = 2.63m, [LeaveType.Sick] = 1.5m, [LeaveType.Marriage] = 1m,
        [LeaveType.Paternity] = 1m, [LeaveType.Maternity] = 1m, [LeaveType.Bereavement] = 1m,
        // 工伤、调休在 HR 表里没有单独的列
        [LeaveType.WorkInjury] = 0.5m, [LeaveType.CompensatoryTime] = 0.5m
    };

    [Fact]
    public void Check_column_adds_up_the_columns_HR_lists_and_nothing_else()
    {
        // HR 给的算法：实际出勤 + 司龄假 + 法定假 + 事假 + 旷工 + 病假 + 婚假 + 陪产假 + 产假 + 丧假；工伤、调休那 1 天不进，比应出勤 26 少 1
        var figures = SummaryFigures.Empty with { ScheduledDays = 26, ActualWorkDays = 12.37m, PublicHolidayDays = 3, AbsentDays = 0.5m };

        PeriodExporter.HrCheckDays(figures, LeaveDays).ShouldBe(25m);
    }

    // 不在职的天、调班少上的天、调休算出勤的天不在表里任何一列，各列相加必然对不上；这类人改看总出勤 + 月缺勤，等于应出勤
    [Theory]
    [InlineData(17, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, 1)]
    public void Rows_with_days_outside_the_listed_columns_check_total_attendance_plus_absence(int notEmployed, int adjustment, int paidRest)
    {
        var figures = SummaryFigures.Empty with { ScheduledDays = 27, ActualWorkDays = 5m, PublicHolidayDays = 3, CreditedLeaveDays = 1m, NotEmployedDays = notEmployed, ScheduleAdjustmentDays = adjustment, PaidRestDays = paidRest };

        PeriodExporter.HrCheckDays(figures, LeaveDays).ShouldBe(27m);
    }
}
