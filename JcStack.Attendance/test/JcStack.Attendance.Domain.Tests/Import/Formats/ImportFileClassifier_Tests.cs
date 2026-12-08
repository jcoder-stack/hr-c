using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using MiniExcelLibs;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class ImportFileClassifier_Tests
{
    private static readonly IImportFileFormat[] Formats =
    {
        new HrRosterFormat(), new ScheduleTemplateFormat(), new WeComPunchFormat(), new WeComLeaveFormat(), new WeComOutingFormat(),
        new WeComBusinessTripFormat(), new WeComMakeupFormat(), new WeComRosterFormat(), new WeComTerminationFormat(), new WeComTagFormat(),
        new OvertimeRequestFormat()
    };

    private static readonly string[] LeaveColumns = { "审批编号", "申请人账号", "当前审批状态", "请假类型", "开始时间", "结束时间", "请假时长" };
    private static readonly string[] OutingColumns = { "审批编号", "申请人账号", "当前审批状态", "开始时间", "结束时间", "外出时长" };
    private static readonly string[] RosterColumns = { "档案编号", "姓名", "考勤组规则", "入职日期", "离职日期", "一级部门" };

    private static ImportFileClassifier Classifier() => new(Formats, new MiniExcelWeComFileReader(), new OvertimeMachineWorkbookReader(), new FrontlineWorkbookReader());

    private static WorkbookSignature Signature(params (string Sheet, string[] Texts)[] sheets)
        => new(sheets.Select(s => s.Sheet).ToList(), sheets.ToDictionary(s => s.Sheet, s => (IReadOnlyList<string>)s.Texts.ToList()));

    [Theory]
    [InlineData("hr-roster.xlsx", ImportKind.HrRoster)]
    [InlineData("punch.xlsx", ImportKind.Punch)]
    [InlineData("leave.xlsx", ImportKind.Leave)]
    [InlineData("outing.xlsx", ImportKind.Outing)]
    [InlineData("business-trip.xlsx", ImportKind.BusinessTrip)]
    [InlineData("makeup.xlsx", ImportKind.Makeup)]
    public void A_WeCom_Export_Is_Recognized_As_Its_Kind(string fixture, ImportKind kind)
    {
        var result = Classifier().Classify(fixture, File.ReadAllBytes(FixturePaths.WeCom(fixture)));

        result.Recognition.ShouldBe(FileRecognition.Recognized);
        result.Parts.Single().Kind.ShouldBe(kind);
    }

    [Fact]
    public void The_Schedule_Template_Is_Recognized()
    {
        var result = Classifier().ClassifySignature(Signature(("排班表", new[] { "账号", "姓名", "开始日期", "结束日期", "考勤组", "班次" }), ("填写说明", new[] { "说明" })));

        result.Parts.Single().Kind.ShouldBe(ImportKind.Schedule);
        result.UnusedSheets.ShouldBe(new[] { "填写说明" });
    }

    [Theory]
    [InlineData("roster.xlsx")]
    [InlineData("termination.xlsx")]
    [InlineData("tag.xlsx")]
    public void A_Retired_Kind_Is_Not_Imported_And_Says_So(string fixture)
    {
        var result = Classifier().Classify(fixture, File.ReadAllBytes(FixturePaths.WeCom(fixture)));

        result.Recognition.ShouldBe(FileRecognition.RetiredKind);
        result.Parts.ShouldBeEmpty();
    }

    [Fact]
    public void The_Punch_Summary_Sheet_Is_Auxiliary_Not_A_Separate_Kind()
    {
        var result = Classifier().ClassifySignature(Signature(
            ("打卡详情", new[] { "日期", "账号", "打卡类型", "实际打卡时间", "打卡状态" }),
            ("概况统计与打卡明细", new[] { "所属规则", "班次" })));

        var part = result.Parts.Single();
        part.Kind.ShouldBe(ImportKind.Punch);
        part.AuxiliarySheets.ShouldBe(new[] { "概况统计与打卡明细" });
        result.UnusedSheets.ShouldBeEmpty();
    }

    [Fact]
    public void A_Workbook_With_Two_Approval_Sheets_Splits_Into_Two_Parts_In_Bulk_Order()
    {
        var result = Classifier().ClassifySignature(Signature(("假勤管理-外出", OutingColumns), ("假勤管理-请假", LeaveColumns)));

        result.Parts.Select(p => p.Kind).ShouldBe(new[] { ImportKind.Leave, ImportKind.Outing });
    }

    [Fact]
    public void A_Second_Roster_Like_Sheet_Is_Reported_As_Unused()
    {
        var result = Classifier().ClassifySignature(Signature(("花名册数据源", RosterColumns), ("花名册副本", RosterColumns)));

        var part = result.Parts.Single();
        part.Sheet.ShouldBe("花名册数据源");
        part.Warning!.ShouldContain("花名册副本");
    }

    public static IEnumerable<object[]> IncompleteCases()
    {
        // 认得的 sheet 缺列：说出缺哪几列
        yield return new object[] { "打卡详情", new[] { "日期", "打卡类型", "实际打卡时间", "打卡状态" }, new[] { "缺列：账号" } };
        // HR 另存时 sheet 名多了个尾随空格：列全对，名字不对，要说出该叫什么
        yield return new object[] { "假勤管理-请假 ", LeaveColumns, new[] { "「假勤管理-请假」", "请假" } };
        // 像花名册但缺列
        yield return new object[] { "花名册", new[] { "档案编号", "姓名", "入职日期" }, new[] { "考勤组规则" } };
    }

    [Theory]
    [MemberData(nameof(IncompleteCases))]
    public void A_Sheet_That_Almost_Matches_Is_Incomplete_And_Says_What_Is_Wrong(string sheet, string[] columns, string[] mentions)
    {
        var result = Classifier().ClassifySignature(Signature((sheet, columns)));

        result.Recognition.ShouldBe(FileRecognition.Incomplete);
        foreach (var text in mentions) result.Message!.ShouldContain(text);
    }

    [Fact]
    public void An_Unrelated_Workbook_Is_Unrecognized_And_Lists_Its_Sheets_But_No_Cell_Text()
    {
        var result = Classifier().ClassifySignature(Signature(("Sheet1", new[] { "张三", "月薪" }), ("Sheet2", new string[0])));

        result.Recognition.ShouldBe(FileRecognition.Unrecognized);
        result.Message!.ShouldContain("Sheet1、Sheet2");
        result.Message!.ShouldNotContain("张三");
    }

    [Fact]
    public void A_Non_Xlsx_Name_Or_Garbage_Bytes_Are_Unreadable_Not_An_Exception()
    {
        var leave = File.ReadAllBytes(FixturePaths.WeCom("leave.xlsx"));
        Classifier().Classify("leave.xls", leave).Recognition.ShouldBe(FileRecognition.Unreadable);
        Classifier().Classify("garbage.xls", new byte[] { 1, 2, 3, 4 }).Message!.ShouldContain(".xls 只支持弹性时长打卡");
        Classifier().Classify("leave.csv", leave).Recognition.ShouldBe(FileRecognition.Unreadable);
        Classifier().Classify("broken.xlsx", new byte[] { 1, 2, 3, 4 }).Recognition.ShouldBe(FileRecognition.Unreadable);
    }

    private static byte[] Xlsx(string sheetName, IEnumerable<IReadOnlyList<object?>> grid, bool header = false)
    {
        var all = grid.ToList();
        var width = all.Max(r => r.Count);
        // MiniExcel 按首行的键定列，所有行补齐到同一宽度
        var rows = all.Select(r => (IDictionary<string, object?>)Enumerable.Range(0, width)
            .ToDictionary(i => ColumnLetters(i), i => i < r.Count ? r[i] : null)).ToList();
        using var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows, printHeader: header, sheetName: sheetName);
        return stream.ToArray();
    }

    private static string ColumnLetters(int index) => index < 26 ? ((char)('A' + index)).ToString() : ColumnLetters(index / 26 - 1) + (char)('A' + index % 26);

    private static byte[] ClerkSheet(params string[] names)
    {
        var header = new object?[] { "NO.", "姓名", "日期" }.Concat(Enumerable.Range(1, 31).Select(d => (object?)d.ToString())).ToArray();
        var weekdays = new object?[] { null, null, "星期", "二" };
        var people = names.Select(n =>
        {
            var row = new object?[34];
            row[0] = "1"; row[1] = n; row[2] = "正班时长"; row[3] = "8";
            return (IReadOnlyList<object?>)row;
        });
        var grid = new List<IReadOnlyList<object?>> { new object?[] { "2026年9月考勤统计表" }, header, weekdays };
        grid.AddRange(people);
        return Xlsx("9月", grid);
    }

    private static List<IReadOnlyList<object?>> MachineGrid() => new()
    {
        new object?[] { null, "考勤日期：2026-11-01～2026-11-14" },
        new object?[] { null, null, null, "工号：", "9001", null, null, null, null, "姓名：", "张三", null, null, null, null, null, null, null, null, null, null, "部门：", "测试部" },
        new object?[] { null, null, "1", "2" },
        new object?[] { null, null, "19:54\n20:47" },
    };

    [Fact]
    public void The_Flexible_Hours_Xls_Export_Is_Recognized()
    {
        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "OvertimeMachine", "overtime-machine.xls"));

        var result = Classifier().Classify("overtime-machine.xls", content);

        result.Recognition.ShouldBe(FileRecognition.Recognized);
        result.Parts.Single().Kind.ShouldBe(ImportKind.OvertimeMachine);
    }

    [Fact]
    public void The_Flexible_Hours_Card_Saved_As_Xlsx_Is_Recognized()
    {
        var result = Classifier().Classify("cards.xlsx", Xlsx("Sheet1", MachineGrid()));

        result.Recognition.ShouldBe(FileRecognition.Recognized);
        var part = result.Parts.Single();
        part.Kind.ShouldBe(ImportKind.OvertimeMachine);
        part.Sheet.ShouldBe("Sheet1");
    }

    [Fact]
    public void A_Clerk_Sheet_Is_Recognized()
    {
        var result = Classifier().Classify("clerk.xlsx", ClerkSheet("张三"));

        result.Recognition.ShouldBe(FileRecognition.Recognized);
        var part = result.Parts.Single();
        part.Kind.ShouldBe(ImportKind.FrontlineSheet);
        part.Sheet.ShouldBe("9月");
    }

    [Fact]
    public void A_Clerk_Sheet_Without_Anyone_Is_Not_Recognized()
    {
        var result = Classifier().Classify("clerk.xlsx", ClerkSheet());

        result.Recognition.ShouldBe(FileRecognition.Unrecognized);
        result.Message!.ShouldContain("表里没有人");
    }

    [Fact]
    public void An_Overtime_Request_Sheet_Is_Recognized_As_Overtime_Not_Retired()
    {
        var grid = new List<IReadOnlyList<object?>>
        {
            new object?[] { "姓名", "岗位", "加班时长（小时）", "加班产出", "加班日期", "开始时间", "结束时间", "备注" },
            new object?[] { "张三", "操作工", "2", "产量", "2026-09-05", "18:00", "20:00", null },
        };

        var result = Classifier().Classify("overtime.xlsx", Xlsx("加班", grid));

        result.Recognition.ShouldBe(FileRecognition.Recognized);
        result.Parts.Single().Kind.ShouldBe(ImportKind.Overtime);
    }
}
