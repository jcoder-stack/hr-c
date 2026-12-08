using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class ShiftMatchSummary_Tests : ShiftMatchTestBase
{
    // 周一到周三有白班打卡，周四周五一张卡都没有，周六没排班却来打了卡
    private async Task SeedWeekWithTwoNoCheckInDaysAsync()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night, Mon, Fri);
        await InsertPunchesAsync(Enumerable.Range(0, 3).SelectMany(i => DayPunches(Mon.AddDays(i))).Concat(DayPunches(Fri.AddDays(1))).ToArray());
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { Emp }, From = Mon, To = Fri });
        var periods = GetRequiredService<IPeriodAppService>();
        await periods.RecalculateAsync("2026-01", new RecalculatePeriodInput());
        await periods.SummarizeAsync("2026-01");
    }

    // 一张卡都没有、也没有单据的工作日按默认班次判整天旷工，与不按打卡匹配的组一样
    [Fact]
    public async Task E4_Days_Without_Any_Punch_Count_As_Absence()
    {
        await SeedWeekWithTwoNoCheckInDaysAsync();

        var figures = await WithUnitOfWorkAsync(async () =>
        {
            var period = (await GetRequiredService<IAttendancePeriodRepository>().FindByCodeAsync("2026-01"))!;
            return (await GetRequiredService<IEmployeePeriodSummaryRepository>().FindAsync(period.Id, Emp))!.Figures;
        });

        figures.CalculatedDays.ShouldBe(5);
        figures.ActualWorkDays.ShouldBe(3m);
        figures.AbsentDays.ShouldBe(2m);
    }

    [Fact]
    public async Task E6_Export_Counts_Off_Schedule_Punch_Days_And_Shows_The_Default_Shift()
    {
        await SeedWeekWithTwoNoCheckInDaysAsync();

        var file = await GetRequiredService<IPeriodExportAppService>().ExportAsync("2026-01", new GetPeriodExportInput());
        using var ms = new MemoryStream();
        await file.GetStream().CopyToAsync(ms);
        ms.Position = 0;
        var summary = MiniExcel.Query(ms, useHeaderRow: true, sheetName: "月度汇总").Cast<IDictionary<string, object>>().Single();
        Convert.ToInt32(summary["没排班有打卡(天)"]).ShouldBe(1);
        (await GetRequiredService<IPeriodSummaryAppService>().GetListAsync("2026-01", new GetPeriodSummaryListInput { MaxResultCount = 10 }))
            .Items.Single().OffSchedulePunchDays.ShouldBe(1);
        ms.Position = 0;
        var days = MiniExcel.Query(ms, useHeaderRow: true, sheetName: "逐日明细").Cast<IDictionary<string, object>>().ToDictionary(d => d["日期"].ToString()!);
        foreach (var pending in new[] { Mon.AddDays(3), Fri })
        {
            var row = days[pending.ToString("yyyy-MM-dd")];
            row["班次"].ShouldBe("白班");
            (row["异常"]?.ToString() ?? "").ShouldContain("旷工");
        }
        days[Mon.ToString("yyyy-MM-dd")]["班次"].ShouldBe("白班");
    }

    [Fact]
    public async Task E3_Saving_New_Windows_With_Recalculation_Rematches_History()
    {
        var (day, night) = await SeedShiftsAsync();
        var groupId = await SeedMatchGroupAsync(day, night, Mon, Fri);
        await InsertPunchesAsync(DayPunches(Mon));
        await RecalculateAsync(Mon, Mon);
        (await RowsAsync(Mon, Mon))[Mon].ShiftId.ShouldBe(day);

        // 白班时段缩到 7:00 前：7:55 的上班卡落进晚班时段
        var input = MatchGroupInput(day, night, TimeSpan.FromHours(7), code: (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceGroupAppService>().GetAsync(groupId))).Code);
        input.RecalculateAfterSave = true;
        await GetRequiredService<IAttendanceGroupAppService>().UpdateAsync(groupId, input);

        var row = (await RowsAsync(Mon, Mon))[Mon];
        row.ShiftId.ShouldBe(night);
        row.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
    }
}
