using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Import;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using NSubstitute;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class PeriodFreshnessChecker_Tests
{
    private static readonly DateOnly From = new(2026, 11, 1);
    private static readonly DateOnly To = new(2026, 11, 30);
    private static readonly DateTime SummarizedAt = new(2026, 11, 5, 10, 0, 0, DateTimeKind.Utc);

    private readonly IRecalculationRunRepository _runs = Substitute.For<IRecalculationRunRepository>();
    private readonly IImportBatchRepository _batches = Substitute.For<IImportBatchRepository>();
    private readonly PeriodFreshnessChecker _checker;
    private readonly AttendancePeriod _period = new(Guid.NewGuid(), null, "2026-11", From, To);

    public PeriodFreshnessChecker_Tests()
    {
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync().ReturnsForAnyArgs(new List<AttendanceGroup>());
        _checker = new PeriodFreshnessChecker(_runs, Substitute.For<IConfigurationChangeTracker>(), _batches, groups,
            Substitute.For<IEmployeeDayScheduleRepository>());
        _period.MarkSummarized(SummarizedAt, 1);
    }

    private static RecalculationRun CompletedRun(DateTime completedAt, bool fromEmployeeSync)
    {
        var run = new RecalculationRun(Guid.NewGuid(), null, From, To, new[] { Guid.NewGuid() }, 1, fromEmployeeSync);
        run.Complete(completedAt);
        return run;
    }

    [Fact]
    public async Task A_per_employee_recalculation_after_the_summary_makes_the_summary_outdated_without_touching_the_period_level_run()
    {
        var periodRun = CompletedRun(SummarizedAt.AddHours(-1), fromEmployeeSync: false);
        var employeeRun = CompletedRun(SummarizedAt.AddHours(1), fromEmployeeSync: true);
        _runs.GetLatestOverlappingAsync(From, To, false, Arg.Any<System.Threading.CancellationToken>()).Returns(periodRun);
        _runs.GetLatestOverlappingAsync(From, To, true, Arg.Any<System.Threading.CancellationToken>()).Returns(employeeRun);

        (await _checker.IsSummaryOutdatedAsync(_period)).ShouldBeTrue();
        (await _checker.CheckAsync(_period)).LastRun.ShouldBe(periodRun);
    }

    [Fact]
    public async Task Summary_is_current_when_nothing_was_recalculated_since()
    {
        var periodRun = CompletedRun(SummarizedAt.AddHours(-1), fromEmployeeSync: false);
        _runs.GetLatestOverlappingAsync(From, To, Arg.Any<bool>(), Arg.Any<System.Threading.CancellationToken>()).Returns(periodRun);

        (await _checker.IsSummaryOutdatedAsync(_period)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    public async Task A_clerk_sheet_imported_after_the_summary_outdates_it(int hoursAfterSummary, bool outdated)
    {
        var periodRun = CompletedRun(SummarizedAt.AddHours(-2), fromEmployeeSync: false);
        _runs.GetLatestOverlappingAsync(From, To, Arg.Any<bool>(), Arg.Any<System.Threading.CancellationToken>()).Returns(periodRun);
        _batches.GetLastFrontlineSheetChangedAtAsync(From, To, Arg.Any<System.Threading.CancellationToken>()).Returns(SummarizedAt.AddHours(hoursAfterSummary));

        (await _checker.IsSummaryOutdatedAsync(_period)).ShouldBe(outdated);
    }
}
