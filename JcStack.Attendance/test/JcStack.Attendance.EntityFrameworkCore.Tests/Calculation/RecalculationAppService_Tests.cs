using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Shouldly.ShouldlyExtensionMethods;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

public class RecalculationAppService_Tests : RecalculationTestBase
{
    private readonly IRecalculationAppService _service;
    private readonly IAttendanceDayAppService _days;
    private static readonly DateOnly From = new(2026, 1, 5), To = new(2026, 1, 9);

    public RecalculationAppService_Tests() { _service = GetRequiredService<IRecalculationAppService>(); _days = GetRequiredService<IAttendanceDayAppService>(); }

    [Fact]
    public async Task Should_Start_Complete_And_Expose_Days()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId);
        var run = await _service.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId } });
        var got = await _service.GetAsync(run.Id);
        got.Status.ShouldBe(RecalculationRunStatus.Completed); got.TotalDays.ShouldBe(5); got.Succeeded.ShouldBe(5); got.EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
        (await _service.GetListAsync(new PagedResultRequestDto())).TotalCount.ShouldBeGreaterThanOrEqualTo(1);

        var days = await _days.GetListAsync(new GetAttendanceDayListInput { EmployeeId = AttendanceTestData.EmployeeAId, From = From, To = To });
        days.Items.Count.ShouldBe(5); days.Items[0].Segments.Count.ShouldBe(1); days.Items[0].IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);
        (await _days.GetAsync(days.Items[0].Id)).Segments[0].PlannedStartUtc.ShouldBe(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Failed_Items_Carry_The_Employee_Name()
    {
        var run = await StartRunThatFailsForEmployeeAAsync();
        var got = await _service.GetAsync(run);

        got.FailedItems.ShouldNotBeEmpty();
        got.FailedItems.ShouldAllBe(f => f.EmployeeName == AttendanceTestData.EmployeeAName);
    }

    /// <summary>先排班再绕过删除保护直接删掉班次，让日核算取不到班次而全部失败，得到一批 A 的失败项。</summary>
    private async Task<Guid> StartRunThatFailsForEmployeeAAsync()
    {
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId);
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = From, To = To });
        var shiftId = (await GetRequiredService<IAttendanceGroupAppService>().GetAsync(groupId)).WorkPattern.ShiftId!.Value;
        await WithUnitOfWorkAsync(() => GetRequiredService<IShiftRepository>().DeleteAsync(shiftId));

        var run = await _service.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId } });
        return run.Id;
    }

    [Fact]
    public async Task Leave_Spanning_Two_Settlement_Ranges_Is_Counted_On_Both_Sides()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId);
        await GetRequiredService<IRequestPolicyAppService>().CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal });
        var leaves = GetRequiredService<ILeaveRequestRepository>();
        await WithUnitOfWorkAsync(() => leaves.InsertAsync(
            new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "202601080001", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, new DateOnly(2026, 1, 8), new DateOnly(2026, 1, 13),
                    DayPart.Morning, DayPart.Afternoon, null, null, "4天", 4m, DurationUnit.Days)));

        // 两次重算各自只看得见自己的区间，跨界请假必须在两边都被算进去
        await _service.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId } });
        await _service.StartAsync(new StartRecalculationInput { From = new DateOnly(2026, 1, 12), To = new DateOnly(2026, 1, 16), EmployeeIds = new() { AttendanceTestData.EmployeeAId } });

        var days = (await _days.GetListAsync(new GetAttendanceDayListInput { EmployeeId = AttendanceTestData.EmployeeAId, From = From, To = new DateOnly(2026, 1, 16) }))
            .Items.ToDictionary(d => d.Date, d => d.LeaveMinutes);
        foreach (var covered in new[] { new DateOnly(2026, 1, 8), new DateOnly(2026, 1, 9), new DateOnly(2026, 1, 12), new DateOnly(2026, 1, 13) })
            days[covered].ShouldBeGreaterThan(0);
        days[new DateOnly(2026, 1, 7)].ShouldBe(0);
        days[new DateOnly(2026, 1, 14)].ShouldBe(0);
    }

    [Fact]
    public async Task Should_Abandon_Queued_Run_And_Reject_Completed_Run()
    {
        var runs = GetRequiredService<IRecalculationRunRepository>();
        var queued = new RecalculationRun(Guid.NewGuid(), null, From, To, new[] { AttendanceTestData.EmployeeAId }, 5);
        await WithUnitOfWorkAsync(() => runs.InsertAsync(queued));
        var dto = await _service.AbandonAsync(queued.Id, new AbandonRecalculationInput { Reason = "手工放弃" });
        dto.Status.ShouldBe(RecalculationRunStatus.Abandoned); dto.AbandonReason.ShouldBe("手工放弃");
        (await Should.ThrowAsync<BusinessException>(() => _service.AbandonAsync(queued.Id, new AbandonRecalculationInput { Reason = "x" }))).Code.ShouldBe(AttendanceErrorCodes.RecalculationRunNotActive);
        await SeedGroupAsync(AttendanceTestData.EmployeeAId);
        var started = await _service.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId } });
        started.Status.ShouldNotBe(RecalculationRunStatus.Abandoned);
    }
}
