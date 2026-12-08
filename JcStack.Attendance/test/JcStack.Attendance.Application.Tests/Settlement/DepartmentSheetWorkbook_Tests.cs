using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class DepartmentSheetWorkbook_Tests
{
    private static readonly DateOnly Oct = new(2026, 10, 1);
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static DepartmentSheetCell Hours(decimal h) => new(h, h.ToString("0.#"));
    private static Dictionary<DateOnly, DepartmentSheetCell> Cells(params (int Day, DepartmentSheetCell Cell)[] days) => days.ToDictionary(d => new DateOnly(2026, 10, d.Day), d => d.Cell);

    /// <summary>10/3、10/10 是周六。甲周六记在加班行，乙（月薪）周六记在正班行，10/10 两行都有。</summary>
    private static DepartmentSheetWorkbook.Sheet Sheet() => new("产品B生产", "2026年10月产品B生产人员考勤统计表", new[]
    {
        new DepartmentSheetWorkbook.Block("B拉", new[]
        {
            new DepartmentSheetWorkbook.Person("甲", Cells((8, Hours(8)), (9, Hours(4)), (12, new DepartmentSheetCell(null, "⊙"))), Cells((8, Hours(2)), (10, Hours(8))),
                new Dictionary<string, decimal> { ["事假"] = 12m, ["病假"] = 0m }, "10月9日请事假4小时；10月12日请事假8小时")
        }),
        new DepartmentSheetWorkbook.Block("A拉", new[]
        {
            new DepartmentSheetWorkbook.Person("乙", Cells((3, Hours(8)), (8, Hours(8)), (10, Hours(8))), Cells((10, Hours(2))), new Dictionary<string, decimal>(), ""),
            new DepartmentSheetWorkbook.Person("查无此人", Cells(), Cells(), new Dictionary<string, decimal>(), "", Blank: true)
        })
    }, new[] { DepartmentSheetColumns.Marriage });

    private static Dictionary<string, XElement> CellsOf(XDocument sheet) => sheet.Descendants(Main + "c").ToDictionary(c => c.Attribute("r")!.Value);

    private static string ColumnOf(Dictionary<string, XElement> cells, int headerRow, string header)
        => new(cells.Single(c => c.Key.EndsWith(headerRow.ToString()) && c.Key.TrimEnd("0123456789".ToCharArray()) + headerRow == c.Key && c.Value.Value == header).Key.TakeWhile(char.IsLetter).ToArray());

    [Fact]
    public void Summary_columns_are_formulas_over_the_day_cells_with_the_same_numbers_cached()
    {
        var cells = CellsOf(DepartmentSheetWorkbook.Worksheet(Sheet(), Oct, 8m, 3).Document);
        // 标题、标记说明、块标题之后：表头在第 4 行，甲在 6、7 行；第二块的表头在第 10 行，乙在 12、13 行
        string Col(string header) => ColumnOf(cells, 4, header);
        (string Formula, decimal Value) At(string header, int row) => (cells[Col(header) + row].Element(Main + "f")!.Value, decimal.Parse(cells[Col(header) + row].Element(Main + "v")!.Value));

        At("正常出勤总时长", 6).ShouldBe(("SUM(D6:AH6)", 12m));
        At("加班总时长", 6).ShouldBe(("SUM(D7:AH7)", 10m));
        At("加班时长（周六）", 6).Value.ShouldBe(8m);
        At("加班时长（周一至五）", 6).Value.ShouldBe(2m);
        // 周一至五 12 小时 ÷ 8，周六只在加班行有数也计 1 天
        At("出勤天数(周一至五)", 6).Value.ShouldBe(1.5m);
        var sixDays = At("出勤天数(周一至六)", 6);
        sixDays.Value.ShouldBe(2.5m);
        sixDays.Formula.ShouldContain("IF(COUNT(M6:M7)>0,1,0)");
        At("月缺勤天数", 6).Value.ShouldBe(1.5m);
        cells[Col("事假（小时）") + 6].Element(Main + "v")!.Value.ShouldBe("12");
        // 为 0 的假别留空；文员表里有婚假列才出这一列
        cells[Col("病假（小时）") + 6].Elements().ShouldBeEmpty();
        cells.Values.ShouldContain(c => c.Value == "婚假（小时）");
        cells.Values.ShouldNotContain(c => c.Value == "请假总时长");

        // 乙：两个周六都记在正班行，10/10 两行都有数只计 1 天
        At("出勤天数(周一至五)", 12).Value.ShouldBe(1m);
        At("出勤天数(周一至六)", 12).Value.ShouldBe(3m);
        // 认不出的人只出名字，不写公式
        cells["B14"].Value.ShouldBe("查无此人");
        cells[Col("正常出勤总时长") + 14].Elements().ShouldBeEmpty();
    }

    [Fact]
    public void The_exported_workbook_reads_back_as_clerk_sheets_with_the_same_people_blocks_and_cells()
    {
        using var stream = DepartmentSheetWorkbook.Write(new[] { Sheet() }, Oct, 8m, new[] { ("数据来源", "系统") });

        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            zip.Entries.Select(e => e.FullName).ShouldBe(new[]
            {
                "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml",
                "xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml", "xl/worksheets/sheet3.xml"
            }, ignoreOrder: true);

        var sheets = new FrontlineWorkbookReader().Read(stream);
        sheets.Select(s => s.SheetName).ShouldBe(new[] { "产品B生产", OvertimePivotSheet.SheetName, DepartmentSheetWorkbook.NotesSheetName });
        var back = sheets[0];
        back.Month.ShouldBe(Oct);
        back.People.Select(p => (p.Name, p.Block)).ShouldBe(new[] { ("甲", 0), ("乙", 1), ("查无此人", 1) });
        back.BlockTitles.ShouldBe(new[] { "B拉", "A拉" });
        back.Columns.ShouldBe(new[] { DepartmentSheetColumns.Marriage });
        var first = back.People[0];
        first.Days[new DateOnly(2026, 10, 9)].Hours.ShouldBe(4m);
        first.Days[new DateOnly(2026, 10, 12)].Marks.ShouldBe(ClerkMarks.PersonalLeave);
        first.OvertimeOn(new DateOnly(2026, 10, 10)).ShouldBe(8m);
        first.Leaves["事假"].Hours.ShouldBe(12m);
        // 另两张表不是考勤统计表，再导入时会被跳过而不是读错
        sheets.Skip(1).ShouldAllBe(s => s.Problem != null);
    }
}
