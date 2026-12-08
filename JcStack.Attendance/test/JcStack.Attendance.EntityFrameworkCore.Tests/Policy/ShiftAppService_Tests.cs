using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Shouldly;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Policy;

public class ShiftAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IShiftAppService _service;
    private readonly IAttendanceDayRepository _dayRepository;

    public ShiftAppService_Tests()
    {
        _service = GetRequiredService<IShiftAppService>();
        _dayRepository = GetRequiredService<IAttendanceDayRepository>();
    }

    [Fact]
    public async Task Should_Create_Fixed_Shift_And_Reject_Duplicate_Code()
    {
        var input = new CreateUpdateShiftDto
        {
            Code = "ST-04",
            Name = "白班",
            Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        };
        var dto = await _service.CreateAsync(input);
        dto.Segments.Count.ShouldBe(1);

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(input));
        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftCodeAlreadyExists);
    }

    [Fact]
    public async Task Should_Store_A_Punch_Window_Ending_The_Next_Day_And_Clear_It()
    {
        CreateUpdateShiftDto Input(string code, TimeSpan? start, TimeSpan? end) => new()
        {
            Code = code, Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5),
            PunchWindowStart = start, PunchWindowEnd = end
        };

        // 末端取次日 02:00：超过 24 小时的 TimeSpan 要能原样存取，前端就是靠它表达「次日」
        var dto = await _service.CreateAsync(Input("PW-1", TimeSpan.FromHours(7), TimeSpan.FromHours(26)));
        dto.PunchWindowStart.ShouldBe(TimeSpan.FromHours(7));
        (await _service.GetAsync(dto.Id)).PunchWindowEnd.ShouldBe(TimeSpan.FromHours(26));

        // 改成留空即回落租户容差
        var cleared = await _service.UpdateAsync(dto.Id, Input("PW-1", null, null));
        cleared.PunchWindowStart.ShouldBeNull(); cleared.PunchWindowEnd.ShouldBeNull();
    }

    [Fact]
    public async Task Should_Fall_Back_To_Default_Sorting_When_Client_Sends_A_Non_Whitelisted_Field()
    {
        CreateUpdateShiftDto Input(string code) => new()
        {
            Code = code,
            Name = "白班",
            Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        };
        await _service.CreateAsync(Input("SORT-B"));
        await _service.CreateAsync(Input("SORT-A"));

        // "Segments.Count" 不是可映射的标量列，直接拼进 OrderBy 会抛表达式解析/翻译异常；
        // 白名单应当把它挡在外面，回落到仓储的默认排序（按 Code）而不是让异常冒泡成 500。
        var page = await _service.GetListAsync(new GetShiftListInput { Filter = "SORT-", Sorting = "Segments.Count desc", MaxResultCount = 10 });
        var codes = page.Items.Select(x => x.Code).ToList();
        codes.ShouldBe(new[] { "SORT-A", "SORT-B" });
    }

    private static CreateUpdateShiftDto FixedInput(string code, string name = "白班") => new()
    {
        Code = code, Name = name, Type = ShiftType.Fixed,
        Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
        LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
    };

    [Fact]
    public async Task Only_Segment_Or_Punch_Window_Changes_Enqueue_A_Schedule_Regeneration()
    {
        var dto = await _service.CreateAsync(FixedInput("SH-WIN1"));

        // 窗口没变，重排几百人的排班没有意义
        var renamed = FixedInput("SH-WIN1B", "改名后的白班");
        renamed.LateToleranceMinutes = 15;
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await _service.UpdateAsync(dto.Id, renamed);
            capture.Captured.ShouldBeEmpty();
        }

        var segments = FixedInput("SH-WIN1B");
        segments.Segments = new() { new() { Index = 0, Start = TimeSpan.FromHours(9), End = TimeSpan.FromHours(18) } };
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await _service.UpdateAsync(dto.Id, segments);
            capture.Captured.ShouldHaveSingleItem().ShouldBeOfType<RegenerateScheduleArgs>();
        }

        var window = FixedInput("SH-WIN1B");
        window.Segments = segments.Segments;
        window.PunchWindowStart = TimeSpan.FromHours(7);
        window.PunchWindowEnd = TimeSpan.FromHours(23.5);
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await _service.UpdateAsync(dto.Id, window);
            capture.Captured.ShouldHaveSingleItem();
        }
    }

    // 组侧和班次侧调用 ImpactOfAsync 时 attendanceGroupId/shiftId 的位置是反的，班次侧还有自己的 changedBeforeSave；
    // 传反了不会抛异常，只会静默查出 0 天、建出 0 条 Run——这条用例专门盯班次侧这两处接线。
    [Fact]
    public async Task Update_Impact_And_Recalculation_Cover_The_Days_Calculated_With_The_Shift()
    {
        var shift = await _service.CreateAsync(FixedInput("SH-IMPACT1"));
        await SeedCalculatedDaysAsync(shift.Id, AttendanceTestData.EmployeeAId, new DateOnly(2026, 6, 1), 2);
        var input = FixedInput("SH-IMPACT1");
        input.LateToleranceMinutes = 15;

        var impact = await _service.GetUpdateImpactAsync(shift.Id, input);
        impact.ChangedFields.ShouldContain("Tolerance");
        impact.Days.ShouldBe(2);

        input.RecalculateAfterSave = true;
        var updated = await _service.UpdateAsync(shift.Id, input);

        updated.RecalculationSkipped.ShouldBeEmpty();
        var created = await GetRequiredService<IRecalculationRunRepository>().GetPagedListAsync(0, 10);
        created.ShouldContain(r => r.DateFrom == new DateOnly(2026, 6, 1) && r.DateTo == new DateOnly(2026, 6, 2));
    }

    private async Task SeedCalculatedDaysAsync(Guid shiftId, Guid employeeId, DateOnly from, int count)
    {
        await WithUnitOfWorkAsync(async () =>
        {
            for (var i = 0; i < count; i++)
                await _dayRepository.InsertAsync(CalculatedDay(employeeId, shiftId, from.AddDays(i)));
        });
    }

    private static AttendanceDay CalculatedDay(Guid employeeId, Guid shiftId, DateOnly date)
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var segment = new SegmentOutcome(0, t, t.AddHours(9), t, t.AddHours(9), t, t.AddHours(9), 540, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
        day.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, AttendanceIssueFlags.None), new[] { segment }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, DayKind.ScheduledWorkday, null, shiftId, null, null, t);
        return day;
    }

    [Fact]
    public async Task Delete_Is_Refused_While_An_Inactive_Group_Still_Cycles_Through_The_Shift()
    {
        var shift = await _service.CreateAsync(FixedInput("SH-DEL-GROUP"));
        var group = new AttendanceGroup(Guid.NewGuid(), null, "AG-DEL-GROUP", "AG-DEL-GROUP", WorkPattern.Cycle(new Guid?[] { null, shift.Id }, new DateOnly(2026, 1, 1)), OvertimeRules());
        group.SetActive(false);
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group));

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(shift.Id));

        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftInUse);
        ex.Data["GroupCount"].ShouldBe(1);
    }

    // 测试时钟在 2026-01-15，2025-12-10 是过去的日期，只看 12 月周期封没封账
    [Theory]
    [InlineData(PeriodStatus.Open)]
    [InlineData(PeriodStatus.Closed)]
    public async Task Past_Schedule_Rows_Block_Delete_Only_While_Their_Period_Is_Open(PeriodStatus status)
    {
        var shift = await _service.CreateAsync(FixedInput("SH-DEL-" + status));
        var date = new DateOnly(2025, 12, 10);
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2025-12", new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31));
        if (status == PeriodStatus.Closed)
            period.Close(null, new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), 480);
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period);
            await GetRequiredService<IEmployeeDayScheduleRepository>().InsertAsync(new EmployeeDaySchedule(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, date,
                new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), shift.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, t, t.AddHours(20))));
        });

        if (status == PeriodStatus.Open)
        {
            var ex = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(shift.Id));
            ex.Code.ShouldBe(AttendanceErrorCodes.ShiftInUse);
            ex.Data["ScheduleCount"].ShouldBe(1);
        }
        else
        {
            await _service.DeleteAsync(shift.Id);
            (await _service.GetListAsync(new GetShiftListInput())).Items.ShouldNotContain(x => x.Id == shift.Id);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task List_Marks_A_Shift_In_Use_Only_While_An_Active_Group_Uses_It(bool groupActive, bool inUse)
    {
        var shift = await _service.CreateAsync(FixedInput("SH-USE-" + groupActive));
        var group = new AttendanceGroup(Guid.NewGuid(), null, "AG-USE-" + groupActive, "AG-USE", WorkPattern.Cycle(new Guid?[] { null, shift.Id }, new DateOnly(2026, 1, 1)), OvertimeRules());
        group.SetActive(groupActive);
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group));

        (await _service.GetListAsync(new GetShiftListInput { MaxResultCount = 1000 })).Items.Single(x => x.Id == shift.Id).InUse.ShouldBe(inUse);
    }

    private static OvertimeRule[] OvertimeRules() => new[]
    {
        new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null),
        new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null)
    };
}
