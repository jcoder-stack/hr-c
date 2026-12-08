using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class AnomalyReportRow_Tests
{
    [Fact]
    public void Total_adds_late_early_absent_and_missing_punch_counts()
    {
        // HR 表里的例子：迟到 5 次、早退 2 次、旷工 7 次、缺卡 5 次，异常合计 19 次；补卡是假勤，不进合计
        var figures = SummaryFigures.Empty with
        {
            LateCount = 5, LateMinutes = 781, EarlyLeaveCount = 2, EarlyLeaveMinutes = 258, AbsentMinutes = 3360,
            MissingCheckInCount = 2, MissingCheckOutCount = 3, MakeupCount = 4
        };

        var row = PeriodExporter.BuildAnomalyReportRow("x", "g", figures, absentDayCount: 7, manual: false);

        row.Total.ShouldBe(19);
        row.MissingCount.ShouldBe(5);
        row.AbsentCount.ShouldBe(7);
        row.AbsentMinutes.ShouldBe(3360);
        row.MakeupCount.ShouldBe(4);
    }

    [Fact]
    public void Nothing_wrong_is_written_as_dashes_like_the_HR_sheet()
    {
        var row = PeriodExporter.BuildAnomalyReportRow("x", "g", SummaryFigures.Empty, absentDayCount: 0, manual: false);

        row.Total.ShouldBe("--");
        row.LateCount.ShouldBe("--");
        row.AbsentMinutes.ShouldBe("--");
    }

    [Fact]
    public void Manually_settled_people_get_blanks_not_dashes()
    {
        var figures = SummaryFigures.Empty with { LateCount = 2, LateMinutes = 30 };

        var row = PeriodExporter.BuildAnomalyReportRow("x", "g", figures, absentDayCount: 1, manual: true);

        row.Total.ShouldBeNull();
        row.LateCount.ShouldBeNull();
    }
}
