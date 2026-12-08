using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineSheetParser_Tests
{
    private const string Range = "考勤日期：2026-11-01～2026-11-14";

    private static List<string?> Row(params (int Col, string Text)[] cells)
    {
        var row = new List<string?>();
        foreach (var (col, text) in cells)
        {
            while (row.Count <= col) row.Add(null);
            row[col] = text;
        }
        return row;
    }

    private static List<string?> PersonRow(string no, string name) =>
        Row((3, "工号："), (4, no), (9, "姓名："), (10, name), (21, "部门："), (22, "测试部"));

    private static List<string?> DayRow(params int[] days) =>
        Row(days.Select(d => (d, d.ToString())).ToArray());

    private static List<IReadOnlyList<string?>> Grid(params List<string?>[] rows) =>
        rows.Cast<IReadOnlyList<string?>>().ToList();

    private static List<string?> Header(string range = Range) => Row((1, range), (10, "制表时间：2026-11-15 08:00:00"));

    [Fact]
    public void Reads_every_card_in_a_cell()
    {
        var sheet = OvertimeMachineSheetParser.Parse(Grid(
            Header(), PersonRow("9001", "张三"), DayRow(1, 2, 3), Row((2, "19:54\n20:47\n     "))));

        sheet.From.ShouldBe(new DateOnly(2026, 11, 1));
        sheet.To.ShouldBe(new DateOnly(2026, 11, 14));
        sheet.Cards.Select(c => (c.MachineNo, c.MachineName, c.Date, c.MinuteOfDay)).ShouldBe(new[]
        {
            ("9001", "张三", new DateOnly(2026, 11, 2), 19 * 60 + 54),
            ("9001", "张三", new DateOnly(2026, 11, 2), 20 * 60 + 47),
        });
    }

    [Fact]
    public void Keeps_cards_before_dawn_on_their_own_date()
    {
        var sheet = OvertimeMachineSheetParser.Parse(Grid(
            Header(), PersonRow("9001", "张三"), DayRow(12, 13), Row((13, "01:31\n21:13"))));

        sheet.Cards.Select(c => (c.Date.Day, c.MinuteOfDay)).ShouldBe(new[] { (13, 91), (13, 21 * 60 + 13) });
    }

    [Fact]
    public void Reads_punch_rows_spanning_several_lines()
    {
        var sheet = OvertimeMachineSheetParser.Parse(Grid(
            Header(), PersonRow("9001", "张三"), DayRow(1, 2),
            Row((1, "08:55")), Row(), Row((2, "09:34\n13:09")),
            PersonRow("9002", "李四"), DayRow(1, 2), Row((1, "10:00"))));

        sheet.PersonCount.ShouldBe(2);
        sheet.Cards.Count(c => c.MachineNo == "9001").ShouldBe(3);
        sheet.Cards.Count(c => c.MachineNo == "9002").ShouldBe(1);
    }

    [Fact]
    public void Person_without_cards_yields_none()
    {
        var sheet = OvertimeMachineSheetParser.Parse(Grid(
            Header(), PersonRow("9003", ""), DayRow(1, 2), Row()));

        sheet.PersonCount.ShouldBe(1);
        sheet.Cards.ShouldBeEmpty();
    }

    [Fact]
    public void Accepts_ascii_tilde_in_the_range()
    {
        var sheet = OvertimeMachineSheetParser.Parse(Grid(
            Header("考勤日期：2026-11-01~2026-11-14"), PersonRow("9001", "张三"), DayRow(1)));

        sheet.To.ShouldBe(new DateOnly(2026, 11, 14));
    }

    public static IEnumerable<object[]> Unreadable()
    {
        yield return new object[] { "无考勤日期", Grid(Row((1, "制表时间：x")), PersonRow("9001", "张三"), DayRow(1)), null! };
        yield return new object[] { "区间跨月", Grid(Header("考勤日期：2026-11-20～2026-12-05"), PersonRow("9001", "张三"), DayRow(1)), null! };
        yield return new object[] { "重复日号", Grid(Header(), PersonRow("9001", "张三"), Row((1, "1"), (2, "1"))), "第3行" };
        yield return new object[] { "日号超区间", Grid(Header(), PersonRow("9001", "张三"), DayRow(1, 15)), "第3行" };
        yield return new object[] { "格子是文字", Grid(Header(), PersonRow("9001", "张三"), DayRow(1), Row((1, "迟到"))), "第4行" };
        yield return new object[] { "时间越界", Grid(Header(), PersonRow("9001", "张三"), DayRow(1), Row((1, "25:10"))), "第4行" };
        yield return new object[] { "卡在没有日号的列", Grid(Header(), PersonRow("9001", "张三"), DayRow(1), Row((5, "08:00"))), "第 6 列" };
        yield return new object[] { "没有人员", Grid(Header()), "没有找到人员" };
        yield return new object[] { "有卡无姓名", Grid(Header(), PersonRow("9001", ""), DayRow(1), Row((1, "08:00"))), "第2行" };
    }

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void Rejects_unreadable_sheets(string _, List<IReadOnlyList<string?>> grid, string? reasonContains)
    {
        var e = Should.Throw<BusinessException>(() => OvertimeMachineSheetParser.Parse(grid));

        e.Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineSheetInvalid);
        if (reasonContains != null) ((string)e.Data["Reason"]!).ShouldContain(reasonContains);
    }
}
