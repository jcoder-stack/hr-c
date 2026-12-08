using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class DepartmentSheet_Tests
{
    private static readonly DateOnly Oct = new(2026, 10, 1);

    private static object?[] Header(params string[] extra)
        => new object?[] { "NO.", "姓名", "日期" }.Concat(Enumerable.Range(1, 31).Select(d => (object?)d.ToString())).Concat(extra).ToArray();

    private static object?[] Row(string name, string kind = "正班时长") => new object?[] { "1", name, kind, "8" };

    /// <summary>HR 把两条线并成一张表的样子：第二块前有空行、标题、标记说明，再重复表头。</summary>
    private static List<IReadOnlyList<object?>> TwoBlocks() => new()
    {
        new object?[] { "2026年10月B拉人员考勤统计表" },
        new object?[] { "标记：事假⊙ 调休◆", null, "工资表算钱" },
        Header("事假(小时)", "婚假（小时）", "请假总时长", "计时周一至周五\n出勤"),
        new object?[] { null, null, "星期", "四" },
        Row("甲"), Row("甲", "加班时长"), Row("乙"),
        new object?[] { },
        new object?[] { "2026年10月A拉人员考勤统计表" },
        new object?[] { "2026", "10" },
        Header("事假(小时)"),
        new object?[] { null, null, "星期", "四" },
        Row("丙")
    };

    [Fact]
    public void A_repeated_header_starts_a_new_block_titled_by_the_line_above_it()
    {
        var sheet = FrontlineSheetParser.Parse("产品B生产", TwoBlocks());

        sheet.People.Select(p => (p.Name, p.Block)).ShouldBe(new[] { ("甲", 0), ("乙", 0), ("丙", 1) });
        sheet.BlockTitles.ShouldBe(new[] { "2026年10月B拉人员考勤统计表", "2026年10月A拉人员考勤统计表" });
        sheet.Columns.ShouldBe(new[] { DepartmentSheetColumns.Marriage, DepartmentSheetColumns.LeaveTotal, DepartmentSheetColumns.HourlyWeekdays });
    }

    [Fact]
    public void Blocks_and_columns_survive_saving_and_content_saved_before_them_reads_as_one_block()
    {
        var sheet = FrontlineSheetParser.Parse("产品B生产", TwoBlocks());
        var back = FrontlineSnapshot.Deserialize(FrontlineSnapshot.Serialize(new[] { new FrontlineUpload("a.xlsx", sheet) })).Single().Sheet;
        back.People.Select(p => p.Block).ShouldBe(new[] { 0, 0, 1 });
        back.BlockTitles.ShouldBe(sheet.BlockTitles);
        back.Columns.ShouldBe(sheet.Columns);

        const string old = """[{"FileName":"a.xlsx","SheetName":"10月","Title":"2026年10月考勤统计表","Month":"2026-10-01","Problem":null,"Note":null,"People":[{"Name":"甲","Days":{},"Overtime":{},"Leaves":{}}]}]""";
        var legacy = FrontlineSnapshot.Deserialize(old).Single().Sheet;
        legacy.BlockTitles.ShouldBeNull();
        var plan = DepartmentSheetLayout.Plan(DepartmentSheetLayout.Place(new[] { new ClerkTable("a.xlsx", legacy) }, "2026-10", Array.Empty<DepartmentSheetSource>(), Array.Empty<DepartmentSheet>()), "2026年10月").Single();
        plan.Blocks.ShouldHaveSingleItem().Title.ShouldBe("2026年10月考勤统计表");
        // 没归并的表：标题里文员沿用的旧年月换成周期的，标记说明不带进标题
        var stale = legacy with { Title = "2026年9月考勤统计表 标记：事假 ⊙" };
        DepartmentSheetLayout.Plan(DepartmentSheetLayout.Place(new[] { new ClerkTable("a.xlsx", stale) }, "2026-10", Array.Empty<DepartmentSheetSource>(), Array.Empty<DepartmentSheet>()), "2026年10月")
            .Single().Title.ShouldBe("2026年10月考勤统计表");
        plan.Columns.ShouldBeEmpty();
    }

    private static DepartmentSheetDay Day(decimal hours = 0, bool pending = false, bool holiday = false, int absent = 0, params (LeaveType, int)[] leaves)
        => new(DepartmentSheetDayState.Employed, pending, hours, holiday, leaves, absent);

    public static TheoryData<DepartmentSheetDay, double?, string> Cells => new()
    {
        { DepartmentSheetDay.Blank with { State = DepartmentSheetDayState.NotHiredYet }, null, "未入职" },
        { DepartmentSheetDay.Blank with { State = DepartmentSheetDayState.Left }, null, "离职" },
        { Day(8) with { State = DepartmentSheetDayState.NotEmployed }, null, "" },
        // 人工核算的人即使有数也不写
        { Day(8) with { State = DepartmentSheetDayState.Manual }, null, "" },
        // 待处理的天不能把算了一半的工时写出去
        { Day(8, pending: true), null, "待处理" },
        { Day(8), 8, "8" },
        // 半天假、部分旷工、节假日上班：有工时就只写工时
        { Day(4.4m, leaves: (LeaveType.Personal, 216)), 4.4, "4.4" },
        { Day(6.5m, absent: 90), 6.5, "6.5" },
        { Day(8, holiday: true), 8, "8" },
        { Day(holiday: true), null, "▲" },
        { Day(leaves: (LeaveType.Personal, 480)), null, "⊙" },
        { Day(leaves: (LeaveType.CompensatoryTime, 480)), null, "◆" },
        { Day(leaves: (LeaveType.Annual, 480)), null, "◎" },
        { Day(leaves: (LeaveType.Sick, 480)), null, "病假" },
        // 一天两种假写时长长的那种
        { Day(leaves: new[] { (LeaveType.Personal, 120), (LeaveType.Sick, 360) }), null, "病假" },
        // 请了假的天剩下的缺勤不再标旷工
        { Day(absent: 240, leaves: (LeaveType.Personal, 240)), null, "⊙" },
        { Day(absent: 480), null, "○" },
        // 周六到岗、工时记在加班行的人：当天请了两小时假，正班格留空而不是写成整天事假
        { Day(leaves: (LeaveType.Personal, 120)) with { WorkedAsOvertime = true }, null, "" },
        { Day(), null, "" }
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void The_regular_cell_shows_hours_first_then_why_there_are_none(DepartmentSheetDay day, double? hours, string text)
    {
        var cell = DepartmentSheetCells.Regular(day, t => t == LeaveType.Sick ? "病假" : "其他假");
        cell.Hours.ShouldBe(hours.HasValue ? (decimal)hours.Value : null);
        cell.Text.ShouldBe(text);
    }

    [Fact]
    public void Overtime_is_only_written_for_days_in_employment()
    {
        DepartmentSheetCells.Overtime(Day(), 2.5m).Hours.ShouldBe(2.5m);
        DepartmentSheetCells.Overtime(Day(), 0m).IsEmpty.ShouldBeTrue();
        DepartmentSheetCells.Overtime(Day() with { State = DepartmentSheetDayState.Left }, 2.5m).IsEmpty.ShouldBeTrue();
    }

    private static ClerkTable Table(string file, string sheet, params string[] names)
        => new(file, new FrontlineSheet(sheet, $"{file}的标题", Oct, null,
            names.Select(n => new FrontlinePerson(n, new Dictionary<DateOnly, FrontlineCell>(), new Dictionary<string, (string, decimal?)>())).ToList(),
            BlockTitles: new[] { $"{file}的标题" }, Columns: Array.Empty<string>()));

    private static DepartmentSheetSource Source(string period, string file, string sheet, Guid? target, int order = 0, string? title = null)
        => new DepartmentSheetSource(Guid.NewGuid(), null, period, DepartmentSheetSource.KeyOf(file), sheet).Assign(target, title, order);

    [Theory]
    [InlineData("产品A质量部9.xlsx", "产品A质量部10.xlsx", true)]
    [InlineData("A 产品B生产 2026.9.XLSX", "a产品B生产2026.10.xlsx", true)]
    [InlineData("产品B生产A拉.xlsx", "产品B生产B拉.xlsx", false)]
    public void Files_differing_only_in_digits_spaces_and_case_are_the_same_source(string a, string b, bool same)
        => (DepartmentSheetSource.KeyOf(a) == DepartmentSheetSource.KeyOf(b)).ShouldBe(same);

    [Fact]
    public void Clerk_tables_merge_into_their_department_sheet_as_blocks_in_the_assigned_order()
    {
        var production = new DepartmentSheet(Guid.NewGuid(), null, "产品B生产", "产品B生产人员考勤统计表", 2);
        var warehouse = new DepartmentSheet(Guid.NewGuid(), null, "仓库考勤", "仓库考勤统计表", 1);
        var tables = new[] { Table("A拉9.xlsx", "9月", "丙"), Table("B拉9.xlsx", "9月", "甲", "乙"), Table("仓储.xlsx", "10月", "丁"), Table("试产线.xlsx", "10月", "戊") };
        var sources = new[]
        {
            Source("2026-10", "A拉10.xlsx", "9月", production.Id, order: 2), Source("2026-10", "B拉10.xlsx", "9月", production.Id, order: 1, title: "B拉"),
            Source("2026-10", "仓储.xlsx", "10月", warehouse.Id)
        };

        var plans = DepartmentSheetLayout.Plan(DepartmentSheetLayout.Place(tables, "2026-10", sources, new[] { production, warehouse }), "2026年10月");

        plans.Select(p => (p.Name, p.Merged)).ShouldBe(new[] { ("仓库考勤", true), ("产品B生产", true), ("试产线", false) });
        plans[1].Title.ShouldBe("2026年10月产品B生产人员考勤统计表");
        plans[1].Blocks.Select(b => (b.Title, string.Join(",", b.Names))).ShouldBe(new[] { ("B拉", "甲,乙"), ("A拉9.xlsx的标题", "丙") });
    }

    [Fact]
    public void A_table_without_its_own_assignment_follows_the_latest_earlier_period_until_changed()
    {
        var sheet = new DepartmentSheet(Guid.NewGuid(), null, "仓库考勤", "仓库考勤统计表", 1);
        var other = new DepartmentSheet(Guid.NewGuid(), null, "一车间考勤", "一车间考勤统计表", 2);
        var tables = new[] { Table("仓储.xlsx", "10月", "丁") };
        var sources = new List<DepartmentSheetSource>
        {
            Source("2026-08", "仓储.xlsx", "10月", other.Id), Source("2026-09", "仓储.xlsx", "10月", sheet.Id),
            // 之后的周期才定的指定不能倒过来用
            Source("2026-11", "仓储.xlsx", "10月", other.Id)
        };
        DepartmentSheetPlan Only() => DepartmentSheetLayout.Plan(DepartmentSheetLayout.Place(tables, "2026-10", sources, new[] { sheet, other }), "2026年10月").Single();

        var placed = DepartmentSheetLayout.Place(tables, "2026-10", sources, new[] { sheet, other }).Single();
        placed.Sheet.ShouldBe(sheet);
        placed.Inherited.ShouldBeTrue();

        // 本周期明确取消归并：不再沿用九月的
        sources.Add(Source("2026-10", "仓储.xlsx", "10月", null));
        Only().Merged.ShouldBeFalse();

        // 指向的部门考勤表删掉了，同样当作没归并
        sources.RemoveAt(sources.Count - 1);
        DepartmentSheetLayout.Plan(DepartmentSheetLayout.Place(tables, "2026-10", sources, new[] { other }), "2026年10月").Single().Merged.ShouldBeFalse();
    }

    [Fact]
    public void Unmerged_tables_get_distinct_sheet_names_that_fit_the_workbook()
    {
        var sheet = new DepartmentSheet(Guid.NewGuid(), null, "产品A", "产品A考勤统计表", 1);
        var tables = new[]
        {
            Table("产品A.xlsx", "自动内三", "甲"), Table("产品A.xlsx", "8楼A线", "乙"), Table("仓储.xlsx", "9月", "丙"), Table("仓储/2026:9月 考勤统计表（文员最终确认版）第二次修改稿.xlsx", "9月", "丁"),
            Table("一车间.xlsx", "9月", "戊")
        };
        // 文员的文件恰好与一张部门考勤表同名
        var sources = new[] { Source("2026-09", "一车间.xlsx", "9月", sheet.Id) };

        var names = DepartmentSheetLayout.Plan(DepartmentSheetLayout.Place(tables, "2026-09", sources, new[] { sheet }), "2026年9月").Select(p => p.Name).ToList();

        names.ShouldBe(new[] { "产品A", "产品A-自动内三", "产品A-8楼A线", "仓储", names[4] });
        names[4].Length.ShouldBeLessThanOrEqualTo(DepartmentSheet.MaxNameLength);
        names[4].ShouldNotContain(":");
        names.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(names.Count);
    }
}
