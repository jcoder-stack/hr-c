using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using Shouldly;
using Volo.Abp.Content;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Punch;

public class PunchRecordAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IPunchRecordAppService _service;
    public PunchRecordAppService_Tests() => _service = GetRequiredService<IPunchRecordAppService>();

    [Fact]
    public async Task Should_Query_By_Local_Date_Range_Including_Night_Shift_Punches_After_Midnight()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        var importer = GetRequiredService<IImportAppService>();
        await importer.ImportAsync(new ImportFileInput { Kind = ImportKind.Punch, File = new RemoteStreamContent(File.OpenRead(FixturePaths.WeCom("punch.xlsx")), "punch.xlsx") });
        var u003 = await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().FindByExternalIdAsync(ExternalIdProvider.WeCom, "u003"));

        var day4 = await _service.GetListAsync(new GetPunchListInput { EmployeeId = u003!.Id, From = new DateOnly(2026, 8, 4), To = new DateOnly(2026, 8, 4) });

        day4.TotalCount.ShouldBe(3);   // 02:03、03:59、08:02（本地 8/4）；19:58 属于 8/3
        day4.Items.Select(p => p.PunchTimeUtc).ShouldBe(day4.Items.Select(p => p.PunchTimeUtc).OrderBy(t => t));
    }

    [Fact]
    public async Task Keyword_Matches_The_Employee_Name_Or_Number()
    {
        await InsertAsync((AttendanceTestData.EmployeeAId, "filter-a"), (AttendanceTestData.EmployeeBId, "filter-b"));

        var hit = await _service.GetListAsync(new GetPunchListInput
        {
            Filter = AttendanceTestData.EmployeeAName, From = new DateOnly(2026, 8, 3), To = new DateOnly(2026, 8, 3)
        });

        hit.Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task Paging_Neither_Repeats_Nor_Drops_Punches_Sharing_A_Timestamp_And_Rows_Carry_Their_Owner()
    {
        var ids = Enumerable.Range(0, 5).Select(i => $"p{i}").ToArray();
        await InsertAsync(ids.Select(id => (AttendanceTestData.EmployeeAId, id)).Append((AttendanceTestData.EmployeeBId, "b-1")).ToArray());

        var seen = new List<PunchRecordDto>();
        for (var skip = 0; skip <= ids.Length; skip += 2)
        {
            var page = await _service.GetListAsync(new GetPunchListInput
            {
                From = new DateOnly(2026, 8, 3), To = new DateOnly(2026, 8, 3), SkipCount = skip, MaxResultCount = 2
            });
            page.TotalCount.ShouldBe(ids.Length + 1);
            seen.AddRange(page.Items);
        }

        seen.Select(p => p.ExternalRecordId).ShouldBe(ids.Append("b-1"), ignoreOrder: true);
        // 一页里混着不同的人，没有姓名就只剩一堆猜不出主人的打卡时间
        var a = seen.First(p => p.EmployeeId == AttendanceTestData.EmployeeAId);
        (a.EmployeeName, a.WeComAccount).ShouldBe((AttendanceTestData.EmployeeAName, AttendanceTestData.EmployeeAWeComId));
        var b = seen.Single(p => p.EmployeeId == AttendanceTestData.EmployeeBId);
        (b.EmployeeName, b.WeComAccount).ShouldBe((AttendanceTestData.EmployeeBName, (string?)null));
    }

    /// <summary>都落在同一时刻：打卡时间这个排序键本来就不唯一。</summary>
    private Task InsertAsync(params (Guid EmployeeId, string ExternalRecordId)[] rows)
    {
        var punchTimeUtc = new DateTime(2026, 8, 3, 2, 0, 0, DateTimeKind.Utc);
        var records = rows.Select(r => new PunchRecord(Guid.NewGuid(), null, r.EmployeeId, punchTimeUtc, PunchSource.WeCom, PunchKind.Normal, r.ExternalRecordId, null, null)).ToList();
        return WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().InsertManyAsync(records));
    }
}
