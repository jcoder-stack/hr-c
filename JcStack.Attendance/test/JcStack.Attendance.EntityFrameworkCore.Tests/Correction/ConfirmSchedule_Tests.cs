using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction;

/// <summary>班次与打卡不符的天：确认无误等于确认排班是对的，改按排班计入判罚，且确认不被随后的重算撤销。</summary>
public class ConfirmSchedule_Tests : CorrectionTestBase
{
    private static readonly Guid Employee = AttendanceTestData.EmployeeAId;
    private static readonly DateOnly NightDay = new(2025, 12, 3);
    private static readonly DateOnly MissingDay = new(2025, 12, 4);

    private readonly ICorrectionAppService _corrections;
    private readonly IPeriodAppService _periods;
    private readonly IPeriodSummaryAppService _summaries;

    public ConfirmSchedule_Tests()
    {
        _corrections = GetRequiredService<ICorrectionAppService>();
        _periods = GetRequiredService<IPeriodAppService>();
        _summaries = GetRequiredService<IPeriodSummaryAppService>();
    }

    private PunchRecord WeCom(DateOnly date, string t, PunchType side)
        => new PunchRecord(Guid.NewGuid(), null, Employee, Utc(date, t), PunchSource.WeCom, PunchKind.Normal, $"{Employee:N}|{date:yyyyMMdd}|{t}", null, null)
            .SetWeComMarks(side, WeComPunchMark.None);

    private async Task SeedAsync()
    {
        await SeedGroupAsync(Employee);
        var punches = GetRequiredService<IPunchRecordRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            await punches.InsertAsync(WeCom(NightDay, "03:00", PunchType.CheckIn));
            await punches.InsertAsync(WeCom(NightDay, "08:07", PunchType.CheckOut));
            await punches.InsertAsync(WeCom(NightDay, "19:49", PunchType.CheckIn));
            await punches.InsertAsync(WeCom(MissingDay, "08:00", PunchType.CheckIn));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
    }

    private async Task<EmployeePeriodDayDto> DayAsync(DateOnly date)
        => (await _summaries.GetEmployeeAsync("2025-12", Employee)).Days.Single(d => d.Date == date);

    private static ConfirmDaysInput Input(params DateOnly[] dates) => new()
    {
        EmployeeId = Employee, PeriodCode = "2025-12", Dates = dates.Length == 0 ? null : dates.ToList(), Reason = "排班无误，是员工打卡方式不同"
    };

    [Fact]
    public async Task Confirming_A_Mismatch_Day_Counts_The_Schedule_Penalties_And_Stays_Confirmed()
    {
        await SeedAsync();
        var before = await DayAsync(NightDay);
        before.IssueFlags.ShouldBe(AttendanceIssueFlags.ShiftMismatch);
        before.LateMinutes.ShouldBe(0);

        var preview = await _corrections.PreviewConfirmAsync(Input(NightDay));
        var day = preview.Confirmable.ShouldHaveSingleItem();
        day.ConfirmsSchedule.ShouldBeTrue();
        day.LateMinutes.ShouldBe(7);

        (await _corrections.ConfirmAsync(Input(NightDay))).ConfirmedCount.ShouldBe(1);

        var after = await DayAsync(NightDay);
        after.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
        after.LateMinutes.ShouldBe(7);
        var active = await GetRequiredService<ICorrectionRepository>().GetListByEmployeeAsync(Employee, NightDay, NightDay, activeOnly: true);
        active.Select(c => c.Kind).OrderBy(k => k).ShouldBe(new[] { CorrectionKind.Confirm, CorrectionKind.ConfirmSchedule });
    }

    [Fact]
    public async Task Revoking_The_Confirmation_Also_Revokes_The_Schedule_Confirmation()
    {
        await SeedAsync();
        await _corrections.ConfirmAsync(Input(NightDay));

        await _corrections.RevokeConfirmationsAsync(Input(NightDay));

        var day = await DayAsync(NightDay);
        day.IssueFlags.ShouldBe(AttendanceIssueFlags.ShiftMismatch);
        (await GetRequiredService<ICorrectionRepository>().GetListByEmployeeAsync(Employee, NightDay, NightDay, activeOnly: true)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Rescheduling_After_Confirming_Judges_The_New_Shift_Again()
    {
        await SeedAsync();
        await _corrections.ConfirmAsync(Input(NightDay));
        var other = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S2-" + Guid.NewGuid().ToString("N")[..6], Name = "S2", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8.5), End = TimeSpan.FromHours(18) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });

        await GetRequiredService<IScheduleOverrideAppService>().CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.Employee, TargetIds = { Employee }, From = NightDay, To = NightDay,
            Kind = ScheduleOverrideKind.ScheduledWorkday, ShiftId = other.Id, Reason = "改排"
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        (await DayAsync(NightDay)).IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();
    }

    [Fact]
    public async Task Batch_Confirm_Skips_Shift_Mismatch_Days()
    {
        await SeedAsync();

        var preview = await _corrections.PreviewConfirmAsync(Input());

        preview.Confirmable.Select(d => d.Date).ShouldContain(MissingDay);
        preview.Confirmable.ShouldNotContain(d => d.Date == NightDay);
        preview.Skipped.ShouldContain(s => s.Date == NightDay && s.Reason == ConfirmSkipReason.ShiftMismatch);
    }

    [Fact]
    public async Task Pending_Mismatch_Days_Are_Summarized_And_Reported_Before_Close()
    {
        await SeedAsync();
        await _periods.SummarizeAsync("2025-12");

        var row = (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { EmployeeId = Employee })).Items.Single();
        row.ShiftMismatchPendingDays.ShouldBe(1);
        row.CalculatedDays.ShouldBe((int)(row.ActualWorkDays + row.AbsentDays + row.LeaveDays) + row.ShiftMismatchPendingDays);

        (await _summaries.GetEmployeeAsync("2025-12", Employee)).Summary.ShiftMismatchPendingDays.ShouldBe(1);

        var readiness = await _periods.GetCloseReadinessAsync("2025-12");
        readiness.ShiftMismatchPendingEmployees.ShouldBe(1);
        readiness.ShiftMismatchPendingDays.ShouldBe(1);
        readiness.CanClose.ShouldBeTrue();
    }

    [Fact]
    public async Task Makeup_Side_Reaches_The_Check()
    {
        await SeedGroupAsync(Employee);
        var makeupPunch = new PunchRecord(Guid.NewGuid(), null, Employee, Utc(NightDay, "08:07"), PunchSource.Makeup, PunchKind.Normal, $"{Employee:N}|makeup", null, null);
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<IPunchRecordRepository>().InsertAsync(WeCom(NightDay, "03:00", PunchType.CheckIn));
            await GetRequiredService<IPunchRecordRepository>().InsertAsync(makeupPunch);
            await GetRequiredService<IPunchRecordRepository>().InsertAsync(WeCom(NightDay, "19:49", PunchType.CheckIn));
            var request = new MakeupRequest(Guid.NewGuid(), null, Employee, $"{Employee:N}|makeup-request", null)
                .SetDetails(NightDay, PunchType.CheckOut, null, Utc(NightDay, "08:07")).LinkPunch(makeupPunch.Id);
            request.SetStatus(ImportedRequestStatus.Approved);
            await GetRequiredService<IMakeupRequestRepository>().InsertAsync(request);
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        (await DayAsync(NightDay)).IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();
    }
}
