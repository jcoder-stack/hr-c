using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Sync;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class PeriodWeComRecords_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private const string Account = "u001";
    private static readonly DateOnly Day = new(2026, 1, 5);

    private readonly IWeComClient _client;
    private readonly IPeriodSummaryAppService _service;

    public PeriodWeComRecords_Tests()
    {
        _client = GetRequiredService<IWeComClient>();
        _service = GetRequiredService<IPeriodSummaryAppService>();
    }

    private async Task<Guid> SeedAsync(bool configured)
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, Account);
        var employee = await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().FindByExternalIdAsync(ExternalIdProvider.WeCom, Account));
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(
            new AttendancePeriod(Guid.NewGuid(), null, "2026-01", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), autoSave: true));
        await WithUnitOfWorkAsync(() => GetRequiredService<IWeComRawPunchRowRepository>().InsertBulkAsync(new[]
        {
            new WeComRawPunchRow(Guid.NewGuid(), null, Guid.NewGuid(), WeComRawSheet.Detail, Account, Day, 1, new[] { new WeComRawCell(null, "打卡状态", "来自文件") })
        }));
        if (configured)
        {
            var settings = GetRequiredService<ISettingManager>();
            await settings.SetGlobalAsync(AttendanceSettings.WeComCorpId, "corp");
            await settings.SetGlobalAsync(AttendanceSettings.WeComAppSecret, "secret");
            await settings.SetGlobalAsync(AttendanceSettings.WeComSyncFrom, "2026-01-01");
        }
        return employee!.Id;
    }

    private Task<(int Punches, int RawRows)> CountsAsync() => WithUnitOfWorkAsync(async () =>
    {
        var from = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var punches = await GetRequiredService<IPunchRecordRepository>().GetListAsync(null, from, from.AddYears(2));
        var raw = await GetRequiredService<IWeComRawPunchRowRepository>().GetListAsync(Account, new DateOnly(2025, 1, 1), new DateOnly(2027, 1, 1));
        return (punches.Count, raw.Count);
    });

    private void ArrangeLive(bool fail = false)
    {
        var report = new WeComDayReport(Day.ToDateTime(TimeOnly.MinValue), "规则", "班次", 0, Array.Empty<WeComShiftSegment>(), 2, 0, 0, null, null,
            Array.Empty<WeComDayReportException>(), 0, Array.Empty<WeComDayReportSpItem>());
        _client.GetDayReportsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(_ =>
            fail ? throw new BusinessException(AttendanceErrorCodes.WeComRequestFailed).WithData("Detail", "checkin/getcheckin_daydata 45009 api freq out of limit")
                 : Task.FromResult<IReadOnlyList<WeComDayReport>>(new List<WeComDayReport> { report }));
        _client.GetPunchDetailsAsync(default!, default!, default, default, default).ReturnsForAnyArgs(new List<WeComPunchDetail>());
    }

    [Fact]
    public async Task Tab_Shows_The_Live_Query_Without_Writing_Anything()
    {
        var employeeId = await SeedAsync(configured: true);
        ArrangeLive();
        var before = await CountsAsync();

        var view = await WithUnitOfWorkAsync(() => _service.GetEmployeeWeComRecordsAsync("2026-01", employeeId));

        view.Source.ShouldBe(WeComRecordsSource.Live);
        view.UnavailableReason.ShouldBe(WeComLiveUnavailableReason.None);
        view.QueriedAtUtc.ShouldNotBeNull();
        view.Summary.Rows.ShouldHaveSingleItem().Date.ShouldBe(Day);
        view.Detail.Rows.ShouldBeEmpty();
        (await CountsAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Failed_Query_Falls_Back_To_The_File_With_The_Reason()
    {
        var employeeId = await SeedAsync(configured: true);
        ArrangeLive(fail: true);

        var view = await WithUnitOfWorkAsync(() => _service.GetEmployeeWeComRecordsAsync("2026-01", employeeId));

        view.Source.ShouldBe(WeComRecordsSource.File);
        view.UnavailableReason.ShouldBe(WeComLiveUnavailableReason.ApiFailed);
        view.UnavailableMessage.ShouldNotBeNullOrWhiteSpace();
        view.Detail.Rows.ShouldHaveSingleItem().Cells.Single().Value.ShouldBe("来自文件");
    }
}
