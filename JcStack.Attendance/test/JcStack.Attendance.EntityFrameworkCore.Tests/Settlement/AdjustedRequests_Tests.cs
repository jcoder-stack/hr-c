using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class AdjustedRequests_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly Monday = new(2025, 12, 1);
    private readonly IAdjustedRequestAppService _adjusted;
    private readonly IPeriodAppService _periods;

    public AdjustedRequests_Tests()
    {
        _adjusted = GetRequiredService<IAdjustedRequestAppService>();
        _periods = GetRequiredService<IPeriodAppService>();
    }

    private Task SeedAsync(params Guid[] employeeIds) => SeedAsync(60, employeeIds);

    private async Task SeedAsync(int minimumMinutes, params Guid[] employeeIds)
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-ADJ", Name = "S", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-ADJ", Name = "G", MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        foreach (var id in employeeIds)
        {
            await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = id, AttendanceGroupId = group.Id, EffectiveDate = Monday });
            await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { id }, From = Monday, To = new DateOnly(2025, 12, 31) });
        }
        await GetRequiredService<IRequestPolicyAppService>().CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal, MinimumMinutes = minimumMinutes });
    }

    /// <summary>当天的小时请假，默认 9:00 起。</summary>
    private async Task LeaveAsync(Guid employeeId, DateOnly day, int minutes, string statedText, TimeOnly? at = null)
    {
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        var start = LocalTime.ToUtc(day.ToDateTime(at ?? new TimeOnly(9, 0)), tz);
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(
            new LeaveRequest(Guid.NewGuid(), null, employeeId, "WC-" + Guid.NewGuid().ToString("N")[..8], null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, day, day, null, null, start, start.AddMinutes(minutes), statedText, minutes / 60m, DurationUnit.Hours)));
    }

    private Task RecalculateAsync(params Guid[] employeeIds)
        => _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput { EmployeeIds = employeeIds.Length == 0 ? null : employeeIds.ToList() });

    [Fact]
    public async Task AdjustedRequests_Lists_Only_Changed_Filters_Pages_And_Survives_Closing()
    {
        var a = AttendanceTestData.EmployeeAId; var b = AttendanceTestData.EmployeeBId;
        await SeedAsync(a, b);
        for (var i = 0; i < 3; i++) await LeaveAsync(a, Monday.AddDays(i), 30, "0.5小时");
        await LeaveAsync(a, Monday.AddDays(3), 60, "1小时");
        await LeaveAsync(b, Monday, 30, "0.5小时");
        await RecalculateAsync();

        var result = await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { MaxResultCount = 50 });

        result.TotalCount.ShouldBe(4);   // 足 1 小时的那张没被折算，不列
        result.EmployeeCount.ShouldBe(2);   // 工作台卡片按人数显示
        var item = result.Items.Single(i => i.EmployeeId == a && i.Date == Monday);
        (item.EmployeeName, item.WeComAccount).ShouldBe((AttendanceTestData.EmployeeAName, AttendanceTestData.EmployeeAWeComId));
        (item.Kind, item.LeaveType, item.RawMinutes, item.EffectiveMinutes).ShouldBe((AppliedRequestKind.Leave, LeaveType.Personal, 30, 60));
        (item.RequestDateFrom, item.RequestDateTo, item.StatedText).ShouldBe((Monday, Monday, "0.5小时"));
        item.Adjustment!.Reasons.ShouldBe(new[] { RequestAdjustmentReason.Minimum });
        item.Adjustment.MinimumMinutes.ShouldBe(60);
        item.DepartmentName.ShouldNotBeNullOrEmpty();

        async Task<Guid[]> ByDepartmentAsync(Guid department, bool includeSub)
            => (await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { DepartmentId = department, IncludeSubDepartments = includeSub, MaxResultCount = 50 })).Items.Select(i => i.EmployeeId).Distinct().ToArray();
        (await ByDepartmentAsync(AttendanceTestData.DepartmentChildId, true)).ShouldBe(new[] { a });
        (await ByDepartmentAsync(AttendanceTestData.DepartmentRootId, false)).ShouldBe(new[] { b });
        (await ByDepartmentAsync(AttendanceTestData.DepartmentRootId, true)).OrderBy(x => x).ShouldBe(new[] { a, b }.OrderBy(x => x));

        async Task AssertFilterAsync(string? filter, long count, params Guid[] employees)
        {
            var r = await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { Filter = filter, MaxResultCount = 50 });
            r.TotalCount.ShouldBe(count);
            r.Items.Select(i => i.EmployeeId).Distinct().ToArray().ShouldBe(employees);
        }
        await AssertFilterAsync(AttendanceTestData.EmployeeAName, 3, a);
        await AssertFilterAsync(AttendanceTestData.EmployeeAWeComId, 3, a);
        await AssertFilterAsync(AttendanceTestData.EmployeeBName, 1, b);
        await AssertFilterAsync("没有这个人", 0);

        var first = await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { Filter = AttendanceTestData.EmployeeAName, SkipCount = 0, MaxResultCount = 2 });
        var second = await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { Filter = AttendanceTestData.EmployeeAName, SkipCount = 2, MaxResultCount = 2 });
        first.TotalCount.ShouldBe(3); second.TotalCount.ShouldBe(3);
        first.Items.Concat(second.Items).Select(i => i.Date).ShouldBe(new[] { Monday, Monday.AddDays(1), Monday.AddDays(2) });

        await _periods.SummarizeAsync("2025-12");
        await _periods.CloseAsync("2025-12");
        (await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { MaxResultCount = 50 })).Items
            .Single(i => i.EmployeeId == a && i.Date == Monday).EffectiveMinutes.ShouldBe(60);
    }

    [Fact]
    public async Task AdjustedRequests_Uncalculated_Day_Absent()
    {
        await SeedAsync(AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId);
        await LeaveAsync(AttendanceTestData.EmployeeAId, Monday, 30, "0.5小时");
        await LeaveAsync(AttendanceTestData.EmployeeBId, Monday, 30, "0.5小时");
        await RecalculateAsync(AttendanceTestData.EmployeeAId);

        var result = await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput());

        result.Items.Select(i => i.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeAId });
    }

    // 一段 50 分钟的假拆成两张交：整串补到 1 小时，补的 10 分钟记在前一张，原因是合算起步
    [Fact]
    public async Task AdjustedRequests_Contiguous_Leaves_Explained_As_One()
    {
        await SeedAsync(AttendanceTestData.EmployeeAId);
        await LeaveAsync(AttendanceTestData.EmployeeAId, Monday, 30, "0.5小时");
        await LeaveAsync(AttendanceTestData.EmployeeAId, Monday, 20, "20分钟", new TimeOnly(9, 30));
        await RecalculateAsync();

        var items = (await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { MaxResultCount = 50 })).Items;

        // 第二张 09:30–09:50 的结尾不在整点半点上，另外按零碎列出
        items.Count.ShouldBe(2);
        items.Single(i => i.Adjustment!.Reasons.Contains(RequestAdjustmentReason.FragmentedTime)).Adjustment!.Reasons.ShouldBe(new[] { RequestAdjustmentReason.FragmentedTime });
        var item = items.Single(i => i.Adjustment!.Reasons.Contains(RequestAdjustmentReason.ContiguousMinimum));
        (item.RawMinutes, item.EffectiveMinutes).ShouldBe((30, 40));
        item.Adjustment!.Reasons.ShouldBe(new[] { RequestAdjustmentReason.ContiguousMinimum });
        (item.Adjustment.MinimumMinutes, item.Adjustment.ChainMinutes).ShouldBe(((int?)60, (int?)50));
    }

    // 起步配 0（即不限制）：零碎单按实际计入，Raw = Effective，仍要列出
    [Fact]
    public async Task AdjustedRequests_Lists_Fragmented_Even_When_Not_Adjusted_And_The_Employee_View_Agrees()
    {
        await SeedAsync(0, AttendanceTestData.EmployeeAId);
        await LeaveAsync(AttendanceTestData.EmployeeAId, Monday, 59, "59分钟");
        await RecalculateAsync();

        var result = await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { MaxResultCount = 50 });

        result.TotalCount.ShouldBe(1);
        var item = result.Items.Single();
        (item.RawMinutes, item.EffectiveMinutes).ShouldBe((59, 59));
        item.Adjustment!.Reasons.ShouldBe(new[] { RequestAdjustmentReason.FragmentedTime });
        (item.Adjustment.StartLocal, item.Adjustment.EndLocal).ShouldBe(("09:00", "09:59"));

        var fromView = (await GetRequiredService<IPeriodSummaryAppService>().GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId))
            .Days.Single(d => d.Date == Monday).AppliedRequests.Single().Adjustment!;
        fromView.Reasons.ShouldBe(item.Adjustment.Reasons);
        (fromView.StartLocal, fromView.EndLocal).ShouldBe(("09:00", "09:59"));
    }

    [Fact]
    public async Task AdjustedRequests_Category_Filter()
    {
        await SeedAsync(AttendanceTestData.EmployeeAId);
        await LeaveAsync(AttendanceTestData.EmployeeAId, Monday, 30, "0.5小时");
        await LeaveAsync(AttendanceTestData.EmployeeAId, Monday.AddDays(1), 65, "65分钟");
        // 09:00–09:31 记 31 分后起步到 60：既折算又零碎，两类都要列出，零碎排在原因最前
        var both = Monday.AddDays(2);
        await LeaveAsync(AttendanceTestData.EmployeeAId, both, 31, "31分钟");
        await RecalculateAsync();

        async Task AssertAsync(AdjustedRequestCategory? category, int max, long total, params DateOnly[] dates)
        {
            var r = await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { Category = category, MaxResultCount = max });
            r.TotalCount.ShouldBe(total);
            r.Items.Select(i => i.Date).ToArray().ShouldBe(dates);
            r.Items.Where(i => i.Date == both).ShouldAllBe(i => i.Adjustment!.Reasons.SequenceEqual(new[] { RequestAdjustmentReason.FragmentedTime, RequestAdjustmentReason.Minimum }));
        }

        await AssertAsync(null, 50, 3, Monday, Monday.AddDays(1), both);
        await AssertAsync(AdjustedRequestCategory.Adjusted, 50, 2, Monday, both);
        await AssertAsync(AdjustedRequestCategory.Fragmented, 50, 2, Monday.AddDays(1), both);
        await AssertAsync(AdjustedRequestCategory.Fragmented, 1, 2, Monday.AddDays(1));
    }

    [Fact]
    public async Task AdjustedRequests_Multi_Day_Fragmented_Leave_Shows_Shift_Edge()
    {
        await SeedAsync(0, AttendanceTestData.EmployeeAId);
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        DateTime At(DateOnly day, int hour, int minute) => LocalTime.ToUtc(day.ToDateTime(new TimeOnly(hour, minute)), tz);
        var start = At(Monday, 14, 10); var end = At(Monday.AddDays(1), 10, 0);
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(
            new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "WC-MULTI", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, Monday, Monday.AddDays(1), null, null, start, end, "跨两天", 5m, DurationUnit.Hours)));
        await RecalculateAsync();

        var fromEndpoint = (await _adjusted.GetListAsync("2025-12", new GetAdjustedRequestsInput { MaxResultCount = 50 })).Items.Single();
        var fromView = (await GetRequiredService<IPeriodSummaryAppService>().GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId))
            .Days.Single(d => d.Date == Monday).AppliedRequests.Single(a => a.RequestId == fromEndpoint.RequestId).Adjustment!;

        fromEndpoint.Date.ShouldBe(Monday);
        (fromEndpoint.Adjustment!.StartLocal, fromEndpoint.Adjustment.EndLocal).ShouldBe(("14:10", "17:30"));
        (fromView.StartLocal, fromView.EndLocal).ShouldBe(("14:10", "17:30"));
    }
}
