using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction;

public class ConfirmInvalidation_Tests : CorrectionTestBase
{
    private static readonly Guid Employee = AttendanceTestData.EmployeeAId;
    private static readonly DateOnly Workday = new(2025, 12, 3);

    private readonly CorrectionManager _manager;
    private readonly ICorrectionRepository _corrections;
    private readonly IAttendanceDayRepository _days;
    private readonly IPeriodAppService _periods;

    public ConfirmInvalidation_Tests()
    {
        _manager = GetRequiredService<CorrectionManager>();
        _corrections = GetRequiredService<ICorrectionRepository>();
        _days = GetRequiredService<IAttendanceDayRepository>();
        _periods = GetRequiredService<IPeriodAppService>();
    }

    private Task RecalculateAsync() => _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

    private async Task<AttendanceDay> DayAsync(DateOnly date)
        => (await WithUnitOfWorkAsync(() => _days.GetListAsync(Employee, date, date))).Single();

    private async Task<AttendanceCorrection> ConfirmCurrentAsync(DateOnly date)
    {
        var day = await DayAsync(date);
        var created = await WithUnitOfWorkAsync(() => _manager.ConfirmAsync(Employee, new List<(DateOnly, DayFigures)> { (date, day.Figures) }, "HR 已核对，数字无误"));
        return created.Single();
    }

    private async Task<AttendanceCorrection> ReloadAsync(Guid id) => await WithUnitOfWorkAsync(() => _corrections.GetAsync(id));

    [Fact]
    public async Task Recalculation_Keeps_A_Confirmation_While_The_Verdict_Holds_And_Revokes_It_Once_The_Verdict_Changes()
    {
        await SeedGroupAsync(Employee);
        await PunchAsync(Employee, Workday, "08:00");
        await RecalculateAsync();
        var confirmation = await ConfirmCurrentAsync(Workday);
        ((ConfirmPayload)confirmation.ReadPayload()).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckOut);
        var runBefore = (await DayAsync(Workday)).RecalculationRunId;

        // 邻日数据变化触发整段重算，这天本身的数据没动
        await PunchAsync(Employee, Workday.AddDays(1), "08:00");
        await RecalculateAsync();
        (await DayAsync(Workday)).RecalculationRunId.ShouldNotBe(runBefore);
        (await ReloadAsync(confirmation.Id)).Status.ShouldBe(CorrectionStatus.Active);

        await PunchAsync(Employee, Workday, "17:20");
        await RecalculateAsync();

        var back = await ReloadAsync(confirmation.Id);
        back.Status.ShouldBe(CorrectionStatus.Revoked);
        back.RevokedBy.ShouldBeNull();
        back.RevokedReason!.ShouldContain("缺下班卡");
        back.RevokedReason.ShouldContain("早退 10 分钟");
    }

    [Fact]
    public async Task Duplicate_Confirmations_Do_Not_Break_Recalculation()
    {
        await SeedGroupAsync(Employee);
        await PunchAsync(Employee, Workday, "08:00");
        await RecalculateAsync();
        var figures = (await DayAsync(Workday)).Figures;
        var duplicates = new List<AttendanceCorrection>();
        foreach (var _ in new[] { 1, 2 })
        {
            var c = new AttendanceCorrection(Guid.NewGuid(), null, Employee, Workday, Workday, ConfirmPayload.From(figures), "HR 已核对，数字无误");
            duplicates.Add(await WithUnitOfWorkAsync(() => _corrections.InsertAsync(c, autoSave: true)));
        }

        await PunchAsync(Employee, Workday, "17:20");
        await RecalculateAsync();

        (await DayAsync(Workday)).Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.EarlyLeave);
        foreach (var c in duplicates) (await ReloadAsync(c.Id)).Status.ShouldBe(CorrectionStatus.Revoked);
    }

    [Fact]
    public async Task Closed_Period_Day_Is_Not_Invalidated()
    {
        await SeedGroupAsync(Employee);
        await PunchAsync(Employee, Workday, "08:00");
        await RecalculateAsync();
        var confirmation = await ConfirmCurrentAsync(Workday);
        await _periods.CloseAsync("2025-12");

        await PunchAsync(Employee, Workday, "17:20");
        await WithUnitOfWorkAsync(() => GetRequiredService<AttendanceDayManager>().CalculateEmployeeAsync(Employee, PeriodFrom, PeriodTo, null));

        (await DayAsync(Workday)).Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut);
        (await ReloadAsync(confirmation.Id)).Status.ShouldBe(CorrectionStatus.Active);
    }
}
