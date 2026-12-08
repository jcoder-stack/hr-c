using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class DepartmentSheetAppService_Tests : PeriodTestBase
{
    private const string Code = "2025-12";
    private readonly IDepartmentSheetAppService _sheets;
    private readonly IImportAppService _imports;

    public DepartmentSheetAppService_Tests()
    {
        _sheets = GetRequiredService<IDepartmentSheetAppService>();
        _imports = GetRequiredService<IImportAppService>();
    }

    /// <summary>文员表：张三 12/1–12/3 各记 8 小时，另有一个系统里没有的人。</summary>
    private static ImportFileInput ClerkSheet()
    {
        var header = new object[] { "NO.", "姓名", "日期" }.Concat(Enumerable.Range(1, 31).Select(d => (object)d.ToString())).Append("事假(小时)").ToArray();
        var weekday = new object[] { "", "", "星期", "一" }.Concat(Enumerable.Repeat((object)"", 29)).ToArray();
        object[] Person(string name) => new object[] { "1", name, "正班时长", "8", "8", "8" }.Concat(Enumerable.Repeat((object)"", 29)).ToArray();
        var rows = new List<object[]> { new object[] { "2025年12月考勤统计表" }, header, weekday, Person(AttendanceTestData.EmployeeAName), Person("王五") };
        var width = rows.Max(r => r.Length);
        var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows.Select(r => Enumerable.Range(0, width).ToDictionary(i => $"c{i}", i => i < r.Length ? r[i] : "")).ToList(), printHeader: false, sheetName: "12月");
        stream.Position = 0;
        return new ImportFileInput { Kind = ImportKind.FrontlineSheet, Month = new DateOnly(2025, 12, 1), File = new RemoteStreamContent(stream, "仓储物流12.xlsx") };
    }

    private async Task PunchAsync(DateOnly date, params string[] times)
    {
        var punches = GetRequiredService<IPunchRecordRepository>();
        foreach (var time in times)
        {
            var utc = date.ToDateTime(TimeOnly.Parse(time), DateTimeKind.Utc).AddHours(-8);
            await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, utc, PunchSource.WeCom, PunchKind.Normal, $"a|{date:yyyy-MM-dd}|{time}", null, null)));
        }
    }

    private async Task<List<FrontlineSheet>> ExportAsync()
    {
        var file = await _sheets.ExportAsync(Code, new ExportDepartmentSheetsInput());
        var stream = new MemoryStream();
        await file.GetStream().CopyToAsync(stream);
        return new FrontlineWorkbookReader().Read(stream);
    }

    [Fact]
    public async Task The_export_takes_people_from_the_clerk_sheet_and_every_number_from_the_system()
    {
        var (dec1, dec2, dec3) = (new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 2), new DateOnly(2025, 12, 3));
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, dec1);
        await PunchAsync(dec1, "08:00", "17:30");
        await PunchAsync(dec3, "08:30", "17:30");
        var periods = GetRequiredService<IPeriodAppService>();
        await periods.RecalculateAsync(Code, new RecalculatePeriodInput());
        await periods.SummarizeAsync(Code);
        (await _imports.ImportAsync(ClerkSheet())).Status.ShouldBe(ImportBatchStatus.Imported);

        // 还没归并：文员表自己成一张表，用文件名
        var setup = await _sheets.GetSetupAsync(Code);
        setup.Plans.ShouldHaveSingleItem().ShouldSatisfyAllConditions(p => p.Name.ShouldBe("仓储物流12"), p => p.Merged.ShouldBeFalse(), p => p.People.ShouldBe(2));

        var sheet = await _sheets.CreateAsync(new CreateUpdateDepartmentSheetDto { Name = "仓库考勤", Title = "仓库考勤统计表", SortOrder = 1 });
        var source = setup.Sources.ShouldHaveSingleItem();
        setup = await _sheets.AssignAsync(Code, new AssignDepartmentSheetSourcesInput
        {
            Sources = { new AssignDepartmentSheetSourceDto { FileName = source.FileName, SheetName = source.SheetName, DepartmentSheetId = sheet.Id } }
        });
        setup.Plans.ShouldHaveSingleItem().Merged.ShouldBeTrue();

        var exported = (await ExportAsync())[0];
        exported.SheetName.ShouldBe("仓库考勤");
        exported.Title.ShouldStartWith("2025年12月仓库考勤统计表");
        exported.People.Select(p => p.Name).ShouldBe(new[] { AttendanceTestData.EmployeeAName, "王五" });

        // 文员三天都记 8；导出的是系统的数：与一线对账里系统那一侧逐天相同，没打卡的 12/2 是旷工而不是 8
        var ours = (await GetRequiredService<IFrontlineReconcileAppService>().GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.ToDictionary(d => d.Date);
        var zhang = exported.People[0];
        ours[dec1].OurHours.ShouldBeGreaterThan(0m);
        zhang.Days[dec1].Hours.ShouldBe(ours[dec1].OurHours);
        zhang.Days[dec3].Hours.ShouldBe(ours[dec3].OurHours);
        zhang.Days[dec2].Marks.ShouldBe(ClerkMarks.Absent);
        // 认不出的人留在表上、整行空
        exported.People[1].Days.Values.ShouldAllBe(c => c.Text == "");
    }

    [Fact]
    public async Task Assignments_are_read_for_the_period_and_everything_before_it()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await GetRequiredService<IPeriodAppService>().RecalculateAsync(Code, new RecalculatePeriodInput());
        var sheet = await _sheets.CreateAsync(new CreateUpdateDepartmentSheetDto { Name = "仓库考勤", Title = "仓库考勤统计表" });
        await _sheets.AssignAsync(Code, new AssignDepartmentSheetSourcesInput
        {
            Sources = { new AssignDepartmentSheetSourceDto { FileName = "仓储物流12.xlsx", SheetName = "12月", DepartmentSheetId = sheet.Id } }
        });
        // 文件名只差月份的同一份表再指定一次：改的是同一条，不是新增
        await _sheets.AssignAsync(Code, new AssignDepartmentSheetSourcesInput
        {
            Sources = { new AssignDepartmentSheetSourceDto { FileName = "仓储物流1.xlsx", SheetName = "12月", DepartmentSheetId = sheet.Id, BlockTitle = "仓库" } }
        });

        var sources = GetRequiredService<IDepartmentSheetSourceRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            (await sources.GetListUpToAsync("2026-01")).ShouldHaveSingleItem().BlockTitle.ShouldBe("仓库");
            (await sources.GetListUpToAsync(Code)).ShouldHaveSingleItem();
            (await sources.GetListUpToAsync("2025-11")).ShouldBeEmpty();
        });
    }
}
