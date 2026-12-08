using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using MiniExcelLibs;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

/// <summary>排班异常：没排班有打卡与班次与打卡不符按人汇总，卡片按人数；导出四张 sheet。</summary>
public class ScheduleAnomaly_Tests : CorrectionTestBase
{
    private static readonly Guid A = AttendanceTestData.EmployeeAId;
    private static readonly Guid B = AttendanceTestData.EmployeeBId;
    private static readonly DateOnly Wed = new(2025, 12, 3);
    private static readonly DateOnly Thu = new(2025, 12, 4);
    private static readonly DateOnly Sat = new(2025, 12, 6);
    private static readonly DateOnly Sun = new(2025, 12, 7);

    private readonly IScheduleAnomalyAppService _service;

    public ScheduleAnomaly_Tests() => _service = GetRequiredService<IScheduleAnomalyAppService>();

    private PunchRecord Punch(Guid employee, DateOnly date, string t, PunchType side)
        => new PunchRecord(Guid.NewGuid(), null, employee, Utc(date, t), PunchSource.WeCom, PunchKind.Normal, $"{employee:N}|{date:yyyyMMdd}|{t}", null, null)
            .SetWeComMarks(side, WeComPunchMark.None);

    private async Task SeedAsync()
    {
        await SeedGroupAsync(A);
        var punches = GetRequiredService<IPunchRecordRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            foreach (var day in new[] { Wed, Thu })
            {
                await punches.InsertAsync(Punch(A, day, "08:07", PunchType.CheckOut));
                await punches.InsertAsync(Punch(A, day, "19:49", PunchType.CheckIn));
            }
            await punches.InsertAsync(Punch(A, Sat, "09:00", PunchType.CheckIn));
            await punches.InsertAsync(Punch(B, Sat, "10:00", PunchType.CheckIn));
        });
        await GetRequiredService<IPeriodAppService>().RecalculateAsync("2025-12", new RecalculatePeriodInput());
    }

    [Fact]
    public async Task Summary_Counts_People_Once_Across_Both_Kinds()
    {
        await SeedAsync();

        var summary = await _service.GetSummaryAsync("2025-12");

        (summary.People, summary.OffSchedulePeople, summary.ShiftMismatchPeople).ShouldBe((2, 2, 1));
    }

    [Fact]
    public async Task People_Lists_Each_Persons_Days_Of_One_Kind()
    {
        await SeedAsync();

        var mismatch = await _service.GetPeopleAsync("2025-12", new GetScheduleAnomalyPeopleInput { Kind = ScheduleAnomalyKind.ShiftMismatch, MaxResultCount = 20 });
        var off = await _service.GetPeopleAsync("2025-12", new GetScheduleAnomalyPeopleInput { Kind = ScheduleAnomalyKind.OffSchedule, MaxResultCount = 20 });

        var person = mismatch.Items.ShouldHaveSingleItem();
        person.EmployeeId.ShouldBe(A);
        person.Days.Select(d => d.Date).ShouldBe(new[] { Wed, Thu });
        person.Days[0].Verdict!.ShouldContain("08:07");
        off.TotalCount.ShouldBe(2);
        off.Items.Single(p => p.EmployeeId == A).Days.ShouldHaveSingleItem().Date.ShouldBe(Sat);
    }

    [Fact]
    public async Task Export_Has_Summary_Two_Kinds_Daily_Detail_And_Notes()
    {
        await SeedAsync();

        var file = await _service.ExportAsync("2025-12");

        using var stream = file.GetStream();
        MiniExcel.GetSheetNames(stream).ShouldBe(new[] { "按考勤组汇总", "没排班有打卡", "班次与打卡不符", "逐天明细", "说明" });
    }

    [Fact]
    public async Task Reviewed_Off_Schedule_Day_Stops_Counting_Until_Its_Punches_Change()
    {
        await SeedGroupAsync(A);
        await PunchAsync(A, Sat, "09:00");
        await PunchAsync(A, Sun, "10:00");
        await GetRequiredService<IPeriodAppService>().RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var written = await _service.MarkOffScheduleReviewedAsync("2025-12", Mark(OffScheduleReason.Incidental, (A, Sat), (A, Wed)));
        written.ShouldBe(1);
        (await _service.MarkOffScheduleReviewedAsync("2025-12", Mark(OffScheduleReason.Overtime, (A, Sat)))).ShouldBe(1);

        (await RowAsync(Sat)).Review!.Reason.ShouldBe(OffScheduleReason.Overtime);
        (await DateAsync(Sat)).Pending.ShouldBe(0);
        (await _service.GetSummaryAsync("2025-12")).OffSchedulePeople.ShouldBe(1);

        await _service.MarkOffScheduleReviewedAsync("2025-12", Mark(OffScheduleReason.Overtime, (A, Sun)));
        var summary = await _service.GetSummaryAsync("2025-12");
        (summary.OffSchedulePeople, summary.OffScheduleReviewedPeople).ShouldBe((0, 1));

        await PunchAsync(A, Sat, "18:00");
        (await DateAsync(Sat)).Pending.ShouldBe(1);
        (await RowAsync(Sat)).Review.ShouldBeNull();

        await _service.RevokeOffScheduleReviewAsync("2025-12", A, Sun);
        (await DateAsync(Sun)).Pending.ShouldBe(1);
    }

    [Fact]
    public async Task Rest_Day_Already_Counted_As_Overtime_Is_Not_Off_Schedule()
    {
        await SeedGroupAsync(A, overtimeEnabled: true);
        await PunchAsync(A, Sat, "09:00");
        await PunchAsync(A, Sun, "09:00");
        await PunchAsync(A, Sun, "18:00");
        await GetRequiredService<IPeriodAppService>().RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var off = await _service.GetPeopleAsync("2025-12", new GetScheduleAnomalyPeopleInput { Kind = ScheduleAnomalyKind.OffSchedule, MaxResultCount = 20 });

        off.Items.ShouldHaveSingleItem().Days.Select(d => d.Date).ShouldBe(new[] { Sat });
    }

    [Fact]
    public async Task Punches_After_Leaving_Are_Not_Off_Schedule()
    {
        await SeedAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var b = await employees.GetAsync(B);
            await employees.UpdateAsync(b.CorrectHireDate(new DateOnly(2025, 1, 1)).Terminate(Thu));
        });

        var off = await _service.GetPeopleAsync("2025-12", new GetScheduleAnomalyPeopleInput { Kind = ScheduleAnomalyKind.OffSchedule, MaxResultCount = 20 });

        off.Items.Select(p => p.EmployeeId).ShouldBe(new[] { A });
    }

    [Fact]
    public async Task Worklist_Appends_People_With_Only_Off_Schedule_Days_After_Issue_People()
    {
        await SeedAsync();
        var issues = GetRequiredService<IIssueAppService>();
        GetEmployeeIssueListInput Input(int skip = 0, int take = 50) => new() { From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 31), IncludeOffSchedule = true, SkipCount = skip, MaxResultCount = take };

        var all = await issues.GetByEmployeeAsync(Input());
        all.Items.Select(i => (i.EmployeeId, i.OffSchedulePendingDays, i.IssueDays > 0)).ShouldBe(new[] { (A, 1, true), (B, 1, false) });
        (await issues.GetByEmployeeAsync(Input(skip: 1, take: 1))).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(B);
        all.TotalCount.ShouldBe(2);

        await _service.MarkOffScheduleReviewedAsync("2025-12", Mark(OffScheduleReason.Incidental, (B, Sat)));
        var only = await issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 31), OffScheduleOnly = true, MaxResultCount = 50 });
        only.Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(A);
        (await issues.GetByEmployeeAsync(Input())).Items.Select(i => i.EmployeeId).ShouldBe(new[] { A });
    }

    [Fact]
    public async Task Employee_Period_Days_Carry_Off_Schedule_Status()
    {
        await SeedAsync();
        var view = GetRequiredService<IPeriodSummaryAppService>();

        (await view.GetEmployeeAsync("2025-12", A)).Days.Single(d => d.Date == Sat).OffSchedule.ShouldNotBeNull().Review.ShouldBeNull();
        await _service.MarkOffScheduleReviewedAsync("2025-12", Mark(OffScheduleReason.Overtime, (A, Sat)));

        var reviewed = await view.GetEmployeeAsync("2025-12", A);
        reviewed.Days.Single(d => d.Date == Sat).OffSchedule!.Review!.Reason.ShouldBe(OffScheduleReason.Overtime);
        reviewed.Days.Where(d => d.Date != Sat).ShouldAllBe(d => d.OffSchedule == null);
    }

    private static MarkOffScheduleReviewedInput Mark(OffScheduleReason reason, params (Guid EmployeeId, DateOnly Date)[] items) => new()
    {
        Reason = reason, Items = items.Select(i => new EmployeeDateDto { EmployeeId = i.EmployeeId, Date = i.Date }).ToList()
    };

    private async Task<OffScheduleDayRowDto> RowAsync(DateOnly date)
        => (await _service.GetOffScheduleDayAsync("2025-12", new GetOffScheduleDayInput { Date = date, MaxResultCount = 20 })).Items.Single(r => r.EmployeeId == A);

    private async Task<OffScheduleDateDto> DateAsync(DateOnly date)
        => (await _service.GetOffScheduleDatesAsync("2025-12")).Items.Single(d => d.Date == date);
}
