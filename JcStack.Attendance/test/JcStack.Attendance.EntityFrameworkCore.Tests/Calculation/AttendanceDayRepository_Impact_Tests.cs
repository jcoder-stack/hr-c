using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

public class AttendanceDayRepository_Impact_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAttendanceDayRepository _repository;
    private static readonly IReadOnlyList<ClosedRange> NoClosedRanges = Array.Empty<ClosedRange>();

    public AttendanceDayRepository_Impact_Tests() => _repository = GetRequiredService<IAttendanceDayRepository>();

    private static AttendanceDay Day(Guid employee, Guid? group, Guid? shift, DateOnly date)
    {
        var d = new AttendanceDay(Guid.NewGuid(), null, employee, date);
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var seg = new SegmentOutcome(0, t, t.AddHours(9), t, t.AddHours(9), t, t.AddHours(9), 540, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
        d.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, AttendanceIssueFlags.None), new[] { seg }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()), 1, DayKind.ScheduledWorkday, group, shift, null, null, t);
        return d;
    }

    [Fact]
    public async Task Counts_Days_And_Distinct_Employees_For_A_Group_Outside_Closed_Ranges()
    {
        var group = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeAId, group, null, new DateOnly(2026, 1, 5)));
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeAId, group, null, new DateOnly(2026, 1, 6)));
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeBId, group, null, new DateOnly(2026, 1, 7)));
        });

        var impact = await WithUnitOfWorkAsync(() => _repository.GetCalculationImpactAsync(group, null, NoClosedRanges));

        impact.Days.ShouldBe(3);
        impact.Employees.ShouldBe(2);
        impact.From.ShouldBe(new DateOnly(2026, 1, 5));
        impact.To.ShouldBe(new DateOnly(2026, 1, 7));
        impact.EmployeeIds.OrderBy(x => x).ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }.OrderBy(x => x));
        impact.IsEmpty.ShouldBeFalse();
        (await WithUnitOfWorkAsync(() => _repository.GetCalculationImpactAsync(Guid.NewGuid(), null, NoClosedRanges))).IsEmpty.ShouldBeTrue();

        var closed = new[] { new ClosedRange(new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 5), "2026-01") };
        var open = await WithUnitOfWorkAsync(() => _repository.GetCalculationImpactAsync(group, null, closed));
        open.Days.ShouldBe(2);
        open.From.ShouldBe(new DateOnly(2026, 1, 6));
        open.To.ShouldBe(new DateOnly(2026, 1, 7));
    }

    [Fact]
    public async Task Excludes_Days_Outside_The_Given_Date_Range()
    {
        var group = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeAId, group, null, new DateOnly(2026, 1, 5)));
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeAId, group, null, new DateOnly(2026, 1, 6)));
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeAId, group, null, new DateOnly(2026, 1, 7)));
        });

        var bounded = await WithUnitOfWorkAsync(() => _repository.GetCalculationImpactAsync(group, null, NoClosedRanges, new DateOnly(2026, 1, 6), new DateOnly(2026, 1, 6)));
        var openEnded = await WithUnitOfWorkAsync(() => _repository.GetCalculationImpactAsync(group, null, NoClosedRanges, new DateOnly(2026, 1, 6)));

        (bounded.Days, bounded.From, bounded.To).ShouldBe((1, (DateOnly?)new DateOnly(2026, 1, 6), (DateOnly?)new DateOnly(2026, 1, 6)));
        (openEnded.Days, openEnded.From, openEnded.To).ShouldBe((2, (DateOnly?)new DateOnly(2026, 1, 6), (DateOnly?)new DateOnly(2026, 1, 7)));
    }

    [Fact]
    public async Task Counts_Days_And_Distinct_Employees_For_A_Shift()
    {
        var shiftX = Guid.NewGuid();
        var shiftY = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeAId, null, shiftX, new DateOnly(2026, 1, 5)));
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeAId, null, shiftX, new DateOnly(2026, 1, 6)));
            await _repository.InsertAsync(Day(AttendanceTestData.EmployeeBId, null, shiftY, new DateOnly(2026, 1, 7)));
        });

        var impact = await WithUnitOfWorkAsync(() => _repository.GetCalculationImpactAsync(null, shiftX, NoClosedRanges));

        impact.Days.ShouldBe(2);
        impact.Employees.ShouldBe(1);
        impact.From.ShouldBe(new DateOnly(2026, 1, 5));
        impact.To.ShouldBe(new DateOnly(2026, 1, 6));
    }
}
