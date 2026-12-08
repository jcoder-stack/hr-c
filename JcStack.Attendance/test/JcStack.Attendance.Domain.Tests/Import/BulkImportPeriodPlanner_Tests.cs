using System;
using System.Linq;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class BulkImportPeriodPlanner_Tests
{
    private static readonly DateOnly Today = new(2026, 10, 3);

    [Fact]
    public void Ranges_From_Several_Batches_Merge_Into_Distinct_Whole_Periods()
    {
        var planned = BulkImportPeriodPlanner.Plan(
            new[] { (new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)), (new DateOnly(2026, 8, 12), new DateOnly(2026, 9, 8)) },
            Array.Empty<PeriodRange>(), Array.Empty<ClosedRange>(), startDay: 1, Today);

        planned.Select(p => (p.Code, p.From, p.To)).ShouldBe(new[]
        {
            ("2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31)),
            ("2026-09", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30))
        });
        planned.ShouldAllBe(p => p.Skip == null);
    }

    [Fact]
    public void A_Closed_Period_Is_Skipped_And_A_Future_Period_Is_Not_Started()
    {
        var planned = BulkImportPeriodPlanner.Plan(
            new[] { (new DateOnly(2026, 8, 20), new DateOnly(2026, 11, 2)) },
            Array.Empty<PeriodRange>(), new[] { new ClosedRange(new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31), "2026-08") }, 1, Today);

        planned.Single(p => p.Code == "2026-08").Skip.ShouldBe(BulkImportPeriodSkip.Closed);
        planned.Single(p => p.Code == "2026-09").Skip.ShouldBeNull();
        planned.Single(p => p.Code == "2026-10").Skip.ShouldBeNull();   // 已开始，当期照算
        planned.Single(p => p.Code == "2026-11").Skip.ShouldBe(BulkImportPeriodSkip.NotStarted);
    }

    [Fact]
    public void A_Registered_Period_Wins_Over_The_Derived_Boundaries()
    {
        // 起始日改过：库里登记的 9 月期从 8-26 开始
        var stored = new[] { new PeriodRange("2026-09", new DateOnly(2026, 8, 26), new DateOnly(2026, 9, 25)) };
        var planned = BulkImportPeriodPlanner.Plan(new[] { (new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 10)) }, stored, Array.Empty<ClosedRange>(), 26, Today);

        planned.Single().ShouldBe(new PlannedPeriod("2026-09", new DateOnly(2026, 8, 26), new DateOnly(2026, 9, 25), null));
    }
}
