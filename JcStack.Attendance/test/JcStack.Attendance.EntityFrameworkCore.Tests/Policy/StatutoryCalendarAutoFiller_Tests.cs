using System;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

/// <summary>1 月补填时那一年已有核算结果：填入的日子要把未封账的周期入队重算，封账的不动。时钟冻结在 2026-01-15。</summary>
public class StatutoryCalendarAutoFiller_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly PastSunday = new(2026, 1, 11);

    private readonly StatutoryCalendarAutoFiller _filler;
    private readonly IHolidayCalendarAppService _calendarService;

    public StatutoryCalendarAutoFiller_Tests()
    {
        _filler = GetRequiredService<StatutoryCalendarAutoFiller>();
        _calendarService = GetRequiredService<IHolidayCalendarAppService>();
    }

    private static StatutoryHolidayYear Published2026() => new StatutoryHolidayYear(Guid.NewGuid(), 2026, "zh-CN", "stub")
        .Succeed(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), "stub",
            [
                new HolidayEntry(PastSunday, HolidayEntryType.WorkdayCompensation, "调休上班", HolidayEntrySource.Statutory),
                new HolidayEntry(new DateOnly(2026, 10, 1), HolidayEntryType.Public, "国庆", HolidayEntrySource.Statutory),
            ]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Filling_Recalculates_Calculated_Days_Only_In_Unsettled_Periods(bool januaryClosed)
    {
        var calendar = await _calendarService.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "CN-2026", Year = 2026, Name = "CN-2026", IsActive = true });
        await _calendarService.SetDefaultAsync(calendar.Id);
        var fallback = await SeedActiveGroupAsync("AF-FALLBACK");
        await SeedCalculatedDayAsync(AttendanceTestData.EmployeeAId, fallback, PastSunday);
        if (januaryClosed) await SeedClosedPeriodAsync("2026-01", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));

        var result = await WithUnitOfWorkAsync(() => _filler.FillAsync(Published2026()));

        result.Outcome.ShouldBe(AutoFillOutcome.Filled);
        result.RecalculationSkipped.ShouldBeEmpty();
        var runs = await GetRequiredService<IRecalculationRunRepository>().GetPagedListAsync(0, 10);
        if (januaryClosed)
        {
            runs.ShouldBeEmpty();
            return;
        }
        var run = runs.ShouldHaveSingleItem();
        run.DateFrom.ShouldBe(PastSunday);
        run.DateTo.ShouldBe(PastSunday);
    }

    [Fact]
    public async Task A_Calendar_That_Was_Not_Written_Is_Not_Recalculated()
    {
        var calendar = await _calendarService.CreateAsync(new CreateUpdateHolidayCalendarDto { Code = "CN-2026", Year = 2026, Name = "CN-2026", IsActive = true });
        await _calendarService.SetDefaultAsync(calendar.Id);
        await _calendarService.ReplaceEntriesAsync(calendar.Id, new ReplaceHolidayEntriesDto { Exclusions = { new DateOnly(2026, 1, 1) } });
        var fallback = await SeedActiveGroupAsync("AF-FALLBACK-KEPT");
        await SeedCalculatedDayAsync(AttendanceTestData.EmployeeAId, fallback, PastSunday);

        var result = await WithUnitOfWorkAsync(() => _filler.FillAsync(Published2026()));

        result.Outcome.ShouldBe(AutoFillOutcome.SkippedNotEmpty);
        (await GetRequiredService<IRecalculationRunRepository>().GetPagedListAsync(0, 10)).ShouldBeEmpty();
    }

    private async Task<Guid> SeedActiveGroupAsync(string code)
    {
        var pattern = WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
        var rules = new[]
        {
            new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 0, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 0, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 0, RoundingMode.Down, null),
        };
        var group = new AttendanceGroup(Guid.NewGuid(), null, code, code, pattern, rules);
        await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group, autoSave: true);
        return group.Id;
    }

    private Task SeedCalculatedDayAsync(Guid employeeId, Guid groupId, DateOnly date) => WithUnitOfWorkAsync(async () =>
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var segment = new SegmentOutcome(0, t, t.AddHours(9), t, t.AddHours(9), t, t.AddHours(9), 540, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
        day.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, AttendanceIssueFlags.None), new[] { segment }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, DayKind.ScheduledWorkday, groupId, null, null, null, t);
        await GetRequiredService<IAttendanceDayRepository>().InsertAsync(day);
    });

    private Task SeedClosedPeriodAsync(string code, DateOnly from, DateOnly to) => WithUnitOfWorkAsync(async () =>
    {
        var period = new AttendancePeriod(Guid.NewGuid(), null, code, from, to);
        period.Close(null, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 480);
        await GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period);
    });
}
