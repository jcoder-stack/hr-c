using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Request;

public class LeaveRequestAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    [Fact]
    public async Task Keyword_Matches_The_Employee_Name_Or_Number_While_Blanks_Do_Not_Filter()
    {
        await SeedTwoRequestsAsync();

        (await GetListAsync("张")).Items.ShouldHaveSingleItem().ExternalRecordId.ShouldBe("filter-a");
        (await GetListAsync("查无此人")).Items.ShouldBeEmpty();
        (await GetListAsync("   ")).Items.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Rows_Carry_The_Employee_Name_And_WeCom_Account()
    {
        await SeedTwoRequestsAsync();

        var items = (await GetListAsync(null)).Items;

        var a = items.Single(i => i.EmployeeId == AttendanceTestData.EmployeeAId);
        a.EmployeeName.ShouldBe(AttendanceTestData.EmployeeAName);
        a.WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        var b = items.Single(i => i.EmployeeId == AttendanceTestData.EmployeeBId);
        b.EmployeeName.ShouldBe(AttendanceTestData.EmployeeBName);
        b.WeComAccount.ShouldBeNull();

        var single = await GetRequiredService<ILeaveRequestAppService>().GetAsync(a.Id);
        single.EmployeeName.ShouldBe(AttendanceTestData.EmployeeAName);
        single.WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
    }

    [Fact]
    public async Task Paging_Slices_The_Range_Without_Changing_The_Total()
    {
        var ids = Enumerable.Range(0, 5).Select(i => $"p{i}").ToArray();
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>()
            .InsertManyAsync(ids.Select(id => NewRequest(AttendanceTestData.EmployeeAId, id)).ToList()));

        var seen = new List<string>();
        for (var skip = 0; skip < ids.Length; skip += 2)
        {
            var page = await GetRequiredService<ILeaveRequestAppService>().GetListAsync(new GetRequestListInput
            {
                From = new DateOnly(2026, 8, 1), To = new DateOnly(2026, 8, 31), SkipCount = skip, MaxResultCount = 2
            });
            page.TotalCount.ShouldBe(ids.Length);
            seen.AddRange(page.Items.Select(i => i.ExternalRecordId));
        }

        seen.ShouldBe(ids, ignoreOrder: true);
    }

    private Task<PagedResultDto<LeaveRequestDto>> GetListAsync(string? filter)
        => GetRequiredService<ILeaveRequestAppService>().GetListAsync(new GetRequestListInput
        {
            Filter = filter, From = new DateOnly(2026, 8, 1), To = new DateOnly(2026, 8, 31)
        });

    private Task SeedTwoRequestsAsync()
        => WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertManyAsync(new[]
        {
            NewRequest(AttendanceTestData.EmployeeAId, "filter-a"),
            NewRequest(AttendanceTestData.EmployeeBId, "filter-b")
        }));

    private static LeaveRequest NewRequest(Guid employeeId, string externalRecordId)
        => new LeaveRequest(Guid.NewGuid(), null, employeeId, externalRecordId, null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, new DateOnly(2026, 8, 10), new DateOnly(2026, 8, 10),
                DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);
}
