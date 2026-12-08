using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using MiniExcelLibs;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class HrRosterFormat_Tests
{
    private static HrRosterParseResult Parse()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("hr-roster.xlsx"));
        return new HrRosterFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public void Should_Parse_The_Fixture_Rows_Fields_And_Row_Errors()
    {
        var parsed = Parse();
        var rows = parsed.Rows;

        // 第二行表头；「/」视为缺这一级部门
        var first = rows.Single(r => r.Name == "张一");
        first.ArchiveNo.ShouldBe("900001");
        first.Gender.ShouldBe("男");
        first.Factory.ShouldBe("工厂甲");
        first.DepartmentSegments.ShouldBe(new[] { "中心A", "部门B", "组C" });
        first.Title.ShouldBe("测试工程师");
        first.Grade.ShouldBe("职员");
        first.GroupName.ShouldBe("考勤组2");
        first.HireDate.ShouldBe(new DateOnly(2025, 3, 1));
        first.LeaveDate.ShouldBeNull();
        var second = rows.Single(r => r.Name == "李二");
        second.Factory.ShouldBeNull();
        second.DepartmentSegments.ShouldBe(new[] { "中心A", "部门D" });
        second.LeaveDate.ShouldBe(new DateOnly(2026, 8, 20));

        // #N/A 当空；档案编号重复的行各自保留
        var na = rows.Single(r => r.Name == "赵四");
        na.Title.ShouldBeNull();
        na.Grade.ShouldBeNull();
        na.GroupName.ShouldBeNull();
        rows.Count(r => r.ArchiveNo == "900002").ShouldBe(2);

        // 没有档案编号的行照常解析
        var wu = rows.Single(r => r.Name == "吴八");
        wu.ArchiveNo.ShouldBeNull();
        wu.HireDate.ShouldBe(new DateOnly(2025, 6, 1));

        parsed.Errors.Select(e => e.RowNo).ShouldBe(new[] { 5, 6, 7 });   // 样例第 5–7 行各有一处错误：姓名为空、入职日期、离职早于入职
    }

    [Fact]
    public async Task Should_Read_A_Header_Split_Across_The_First_Two_Rows()
    {
        // 合并版花名册：序号 / 档案编号 / 姓名 在第 1 行（第 2 行这几格为空），其余列名在第 2 行，第 1 行是分组标题
        var sheet = new List<Dictionary<string, object?>>
        {
            Cells("序号", "档案编号", "姓名", "基本信息", null, null, null, "劳动关系", null, null),
            Cells(null, null, null, "性别", "一级部门", "二级部门", "考勤组规则", "入职日期", "离职日期", "职务"),
            Cells("1", "900101", "周一", "女", "中心A", "部门B", "考勤组2", "2025-03-01", null, "专员"),
            Cells("2", "900102", "周二", "男", "中心A", null, "考勤组1", "2024-07-15", "2026-08-31", null),
        };
        using var stream = new MemoryStream();
        await MiniExcel.SaveAsAsync(stream, sheet, printHeader: false, sheetName: "8月花名册");
        stream.Position = 0;

        var result = new HrRosterFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Errors.ShouldBeEmpty();
        result.Rows.Count.ShouldBe(2);
        var first = result.Rows[0];
        first.ArchiveNo.ShouldBe("900101");
        first.Name.ShouldBe("周一");
        first.Gender.ShouldBe("女");
        first.DepartmentSegments.ShouldBe(new[] { "中心A", "部门B" });
        first.GroupName.ShouldBe("考勤组2");
        first.Title.ShouldBe("专员");
        first.HireDate.ShouldBe(new DateOnly(2025, 3, 1));
        result.Rows[1].LeaveDate.ShouldBe(new DateOnly(2026, 8, 31));
    }

    [Fact]
    public async Task Should_Skip_Empty_Department_Levels_And_Flag_An_Empty_First_Level()
    {
        var sheet = new List<Dictionary<string, object?>>
        {
            Cells("档案编号", "姓名", "一级部门", "二级部门", "三级部门", "考勤组规则", "入职日期", "离职日期"),
            Cells("900201", "钱一", "/", "行政部", null, "考勤组1", "2025-01-01", null),
            Cells("900202", "钱二", "/", "#N/A", "/", "考勤组1", "2025-01-01", null),
            Cells("900203", "钱三", "中心A", "/", "组C", "考勤组1", "2025-01-01", null),
            Cells("900204", "钱四", "/", "/", "组C", "考勤组1", "2025-01-01", null),
        };
        using var stream = new MemoryStream();
        await MiniExcel.SaveAsAsync(stream, sheet, printHeader: false);
        stream.Position = 0;

        var rows = new HrRosterFormat().Parse(new MiniExcelWeComFileReader(), stream).Rows;

        var slash = rows.Single(r => r.Name == "钱一");
        slash.DepartmentSegments.ShouldBe(new[] { "行政部" });
        slash.FirstLevelDepartmentEmpty.ShouldBeTrue();
        var none = rows.Single(r => r.Name == "钱二");
        none.DepartmentSegments.ShouldBeEmpty();
        none.FirstLevelDepartmentEmpty.ShouldBeTrue();
        var gap = rows.Single(r => r.Name == "钱三");
        gap.DepartmentSegments.ShouldBe(new[] { "中心A", "组C" });
        gap.FirstLevelDepartmentEmpty.ShouldBeFalse();
        gap.MiddleLevelDepartmentEmpty.ShouldBeTrue();
        slash.MiddleLevelDepartmentEmpty.ShouldBeFalse();
        none.MiddleLevelDepartmentEmpty.ShouldBeFalse();
        var thirdOnly = rows.Single(r => r.Name == "钱四");
        thirdOnly.FirstLevelDepartmentEmpty.ShouldBeTrue();
        thirdOnly.MiddleLevelDepartmentEmpty.ShouldBeFalse();
    }

    private static HrRosterParseResult ParseSheet(params Dictionary<string, object?>[] sheet)
    {
        using var stream = new MemoryStream();
        MiniExcel.SaveAsAsync(stream, sheet.ToList(), printHeader: false).GetAwaiter().GetResult();
        stream.Position = 0;
        return new HrRosterFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public void Roster_Without_Pay_Mark_Columns_Leaves_Every_PayMark_Null()
    {
        var result = ParseSheet(
            Cells("档案编号", "姓名", "一级部门", "考勤组规则", "入职日期", "离职日期"),
            Cells("900301", "孙一", "中心A", "考勤组1", "2025-01-01", null),
            Cells("900302", "孙二", "中心A", "考勤组1", "2025-02-01", null));

        result.Rows.ShouldAllBe(r => r.PayMark == null);
    }

    [Fact]
    public void Pay_Mark_Columns_Resolve_To_Marked_Unmarked_Or_Ambiguous_Per_Row()
    {
        var result = ParseSheet(
            Cells("档案编号", "姓名", "一级部门", "考勤组规则", "入职日期", "离职日期", "月薪", "普工计时", "计时", "计件"),
            Cells("900311", "冯一", "中心A", "考勤组1", "2025-01-01", null, null, null, "是", null),
            Cells("900312", "冯二", "中心A", "考勤组1", "2025-01-01", null, "/", "#N/A", null, "/"),
            Cells("900313", "冯三", "中心A", "考勤组1", "2025-01-01", null, "是", null, null, "是"));

        var marked = result.Rows.Single(r => r.Name == "冯一").PayMark!;
        marked.State.ShouldBe(PayMarkState.Marked);
        marked.Value.ShouldBe(PayType.Hourly);
        result.Rows.Single(r => r.Name == "冯二").PayMark!.State.ShouldBe(PayMarkState.Unmarked);
        result.Rows.Single(r => r.Name == "冯三").PayMark!.State.ShouldBe(PayMarkState.Ambiguous);
    }

    [Fact]
    public void Labor_Entity_Column_Presence_Is_Told_Apart_From_An_Empty_Cell()
    {
        var without = ParseSheet(
            Cells("档案编号", "姓名", "一级部门", "考勤组规则", "入职日期", "离职日期"),
            Cells("900321", "褚一", "中心A", "考勤组1", "2025-01-01", null));
        without.Rows.Single().HasLaborEntityColumn.ShouldBeFalse();

        var withEmptyCell = ParseSheet(
            Cells("档案编号", "姓名", "一级部门", "考勤组规则", "入职日期", "离职日期", "劳动关系主体"),
            Cells("900322", "褚二", "中心A", "考勤组1", "2025-01-01", null, null));
        var row = withEmptyCell.Rows.Single();
        row.HasLaborEntityColumn.ShouldBeTrue();
        row.LaborEntity.ShouldBeNull();
    }

    private static Dictionary<string, object?> Cells(params object?[] values)
        => values.Select((v, i) => (Key: ((char)('A' + i)).ToString(), Value: v)).ToDictionary(x => x.Key, x => x.Value);
}
