using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class LeaveComparison_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly Monday = new(2025, 12, 1);
    private readonly ILeaveComparisonAppService _comparisons;
    private readonly IPeriodAppService _periods;

    public LeaveComparison_Tests()
    {
        _comparisons = GetRequiredService<ILeaveComparisonAppService>();
        _periods = GetRequiredService<IPeriodAppService>();
    }

    private async Task SeedAsync(params Guid[] employeeIds)
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-CMP", Name = "S", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-CMP", Name = "G", MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        foreach (var id in employeeIds)
        {
            await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = id, AttendanceGroupId = group.Id, EffectiveDate = Monday });
            await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { id }, From = Monday, To = new DateOnly(2025, 12, 31) });
        }
        await GetRequiredService<IRequestPolicyAppService>().CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal, DeductLunch = true });
    }

    private async Task<Guid> LeaveAsync(Guid employeeId, DateTime startLocal, DateTime endLocal, decimal statedHours)
    {
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        var leave = new LeaveRequest(Guid.NewGuid(), null, employeeId, "WC-" + Guid.NewGuid().ToString("N")[..8], null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, DateOnly.FromDateTime(startLocal), DateOnly.FromDateTime(endLocal), null, null,
                LocalTime.ToUtc(startLocal, tz), LocalTime.ToUtc(endLocal, tz), $"{statedHours}小时", statedHours, DurationUnit.Hours);
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(leave));
        return leave.Id;
    }

    private Task<LeaveComparisonListResultDto> ListAsync(LeaveComparisonTab tab)
        => _comparisons.GetListAsync("2025-12", new GetLeaveComparisonsInput { Tab = tab, MaxResultCount = 50 });

    private Task RecalculateAsync() => _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

    [Fact]
    public async Task HR_Picks_A_Side_Per_Leave_And_A_WeCom_Edit_Reopens_It()
    {
        var a = AttendanceTestData.EmployeeAId; var b = AttendanceTestData.EmployeeBId;
        await SeedAsync(a, b);
        var mon = Monday.ToDateTime(TimeOnly.MinValue);
        // 16:30–18:30 班内只有 60 分钟，企微记 2 小时
        var single = await LeaveAsync(a, mon.AddHours(16.5), mon.AddHours(18.5), 2);
        // 周一 16:00 到周二 10:00：系统按两天班内 90 + 120 计，企微记 10 小时
        var crossDay = await LeaveAsync(b, mon.AddHours(16), mon.AddDays(1).AddHours(10), 10);
        await LeaveAsync(a, mon.AddDays(2).AddHours(9), mon.AddDays(2).AddHours(10), 1);   // 两边一致，不列
        // 只有上班卡：缺下班卡不折旷工，下午的班内时间没被占，选企微时 2 小时能照计
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().InsertAsync(
            new PunchRecord(Guid.NewGuid(), null, a, LocalTime.ToUtc(mon.AddHours(8), tz), PunchSource.WeCom, PunchKind.Normal, "P-CMP-1", null, null)));
        await RecalculateAsync();

        var list = await ListAsync(LeaveComparisonTab.SingleDay);
        var item = list.Items.ShouldHaveSingleItem();
        (item.LeaveRequestId, item.StatedMinutes, item.SystemMinutes, item.CountedMinutes, item.DiffMinutes, item.Status).ShouldBe((single, 120, 60, 60, 60, LeaveComparisonStatus.Pending));
        (list.SingleDayPending, list.CrossDayPending).ShouldBe((1, 1));
        // 依据说清系统为什么是 60：班次到 17:30，单据 17:30 之后的 60 分钟在下班后不计
        var basis = item.Basis!;
        (basis.ShiftEndLocal, basis.InShiftStartLocal, basis.InShiftEndLocal, basis.AfterShiftMinutes, basis.InShiftMinutes).ShouldBe(("17:30", "16:30", "17:30", 60, 60));
        var cross = (await ListAsync(LeaveComparisonTab.CrossDay)).Items.ShouldHaveSingleItem();
        (cross.LeaveRequestId, cross.SystemMinutes, cross.DayCount, cross.Basis!.CountedDays).ShouldBe((crossDay, 210, 2, 2));

        // 跨天的按系统算，只能确认按系统
        (await Should.ThrowAsync<BusinessException>(() => _comparisons.DecideAsync("2025-12", crossDay, new DecideLeaveComparisonInput { Side = LeaveDurationSide.Stated })))
            .Code.ShouldBe(AttendanceErrorCodes.LeaveComparisonNotEligible);
        await _comparisons.DecideAsync("2025-12", crossDay, new DecideLeaveComparisonInput { Side = LeaveDurationSide.System });

        await _comparisons.DecideAsync("2025-12", single, new DecideLeaveComparisonInput { Side = LeaveDurationSide.Stated });
        await RecalculateAsync();
        list = await ListAsync(LeaveComparisonTab.SingleDay);
        item = list.Items.Single();
        (item.Status, item.Decision!.Side, item.SystemMinutes, item.CountedMinutes).ShouldBe((LeaveComparisonStatus.Decided, LeaveDurationSide.Stated, 60, 120));
        (list.SingleDayPending, list.CrossDayPending).ShouldBe((0, 0));

        // 企微把时长改成 2.5 小时：之前的选择不再适用，回到待确认、按系统计
        await WithUnitOfWorkAsync(async () =>
        {
            var repo = GetRequiredService<ILeaveRequestRepository>();
            var leave = await repo.GetAsync(single);
            leave.SetDetails(leave.LeaveType, leave.Category, leave.Granularity, leave.DateFrom, leave.DateTo, null, null, leave.StartUtc, leave.EndUtc, "2.5小时", 2.5m, DurationUnit.Hours);
            await repo.UpdateAsync(leave);
        });
        await RecalculateAsync();
        item = (await ListAsync(LeaveComparisonTab.SingleDay)).Items.Single();
        (item.Status, item.StaleStatedText, item.CountedMinutes).ShouldBe((LeaveComparisonStatus.Pending, "2小时", 60));

        await _comparisons.RevokeAsync("2025-12", single);
        (await ListAsync(LeaveComparisonTab.SingleDay)).Items.Single().StaleStatedText.ShouldBeNull();
    }
}
