using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Settlement.SummaryScenario;

namespace JcStack.Attendance.Settlement;

/// <summary>月报要「周一至五晚上」「周六日全天」两列加班：加班按日期的星期几拆成周一至五、周六、周日三项。
/// 给了核对后的逐日数就用它，否则取日结果里系统算的。</summary>
public class PeriodSummarizer_Overtime_Tests
{
    private static readonly DateOnly Monday = new(2026, 10, 12);
    private static readonly DateOnly Saturday = new(2026, 10, 17);
    private static readonly DateOnly Sunday = new(2026, 10, 18);

    private static DayResult Overtime(int minutes) { var r = Normal(); return r with { Figures = r.Figures with { OvertimeMinutes = minutes } }; }

    private static SummaryScenario Week() => new SummaryScenario().Workday(Monday, Overtime(120)).Workday(Saturday, Overtime(480)).RestDay(Sunday, Overtime(300));

    [Fact]
    public void System_overtime_splits_by_the_weekday_of_its_date()
    {
        var f = Week().Run().Figures;

        (f.WeekdayOvertimeMinutes, f.SaturdayOvertimeMinutes, f.SundayOvertimeMinutes).ShouldBe((120, 480, 300));
        f.OvertimeMinutes.ShouldBe(900);
    }

    [Fact]
    public void Reviewed_overtime_replaces_the_system_figure_day_by_day()
    {
        // 周一核对成 90；周六没出现在核对结果里即不计；周日照 300；另有一天没有日结果但 HR 手填了 60
        var reviewed = new Dictionary<DateOnly, int> { [Monday] = 90, [Sunday] = 300, [Monday.AddDays(1)] = 60 };

        var f = PeriodSummarizer.Summarize(Week().Build() with { ReviewedOvertimeMinutes = reviewed }).Figures;

        (f.WeekdayOvertimeMinutes, f.SaturdayOvertimeMinutes, f.SundayOvertimeMinutes).ShouldBe((150, 0, 300));
        f.OvertimeMinutes.ShouldBe(450);
    }
}
