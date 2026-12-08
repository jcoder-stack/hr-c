using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Punch;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class WeComReconcileAppService_Tests : PeriodTestBase
{
    private readonly IWeComReconcileAppService _reconcile;
    private readonly IPeriodAppService _periods;

    public WeComReconcileAppService_Tests()
    {
        _reconcile = GetRequiredService<IWeComReconcileAppService>();
        _periods = GetRequiredService<IPeriodAppService>();
    }

    private static WeComReconcileInput Upload(params object[][] people)
    {
        var rows = new List<object[]>
        {
            new object[] { "上下班打卡_月报", "", "", "" },
            new object[] { "姓名", "账号", "考勤概况", "" },
            new object[] { "", "", "应出勤天数(天)", "迟到次数(次)" }
        }.Concat(people);
        var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows.Select(r => r.Select((v, i) => (Key: $"c{i}", v)).ToDictionary(x => x.Key, x => x.v)).ToList(), printHeader: false);
        stream.Position = 0;
        return new WeComReconcileInput { File = new RemoteStreamContent(stream, "月报.xlsx") };
    }

    private async Task PunchAsync(Guid employeeId, DateOnly date, params string[] times)
    {
        var punches = GetRequiredService<IPunchRecordRepository>();
        foreach (var time in times)
        {
            var utc = date.ToDateTime(TimeOnly.Parse(time), DateTimeKind.Utc).AddHours(-8);
            await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, utc, PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date:yyyy-MM-dd}|{time}", null, null)));
        }
    }

    [Fact]
    public async Task Compares_the_report_with_period_summaries_and_lists_people_on_one_side_only()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:00", "17:30");
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 3), "08:10", "17:30");
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _periods.SummarizeAsync("2025-12");

        var result = await _reconcile.ReconcileAsync("2025-12", Upload(
            new object[] { "A", AttendanceTestData.EmployeeAWeComId.ToUpperInvariant(), 23, 2 },
            new object[] { "幽灵", "ghost", 23, 0 }));

        result.ReportPeople.ShouldBe(2);
        result.SummaryOutdated.ShouldBeFalse();
        var a = result.People.Single();
        a.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        a.Cells.Single().Column.ShouldBe("迟到次数");
        a.Cells.Single().Ours.ShouldBe(1m);
        result.DifferPeople.ShouldBe(1);
        result.Columns.Single(c => c.Key == "应出勤天数").Agree.ShouldBe(1);
        result.OnlyInWeCom.Select(w => w.Account).ShouldBe(new[] { "ghost" });
        result.OnlyInHrc.Select(w => w.EmployeeId).ShouldBe(new Guid?[] { AttendanceTestData.EmployeeBId });

        // 再传一份只覆盖不追加；打开页面时读回最近一次的内容现比
        await _reconcile.ReconcileAsync("2025-12", Upload(new object[] { "A", AttendanceTestData.EmployeeAWeComId, 23, 1 }));
        var reopened = await _reconcile.GetAsync("2025-12");
        reopened.ReportPeople.ShouldBe(1);
        reopened.DifferPeople.ShouldBe(0);
        reopened.SavedAtUtc.ShouldNotBeNull();
        (await GetRequiredService<IReconcileSnapshotRepository>().GetCountAsync()).ShouldBe(1);
    }
}
