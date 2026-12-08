using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineWorkbook_Tests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly Guid Group = Guid.NewGuid(), Other = Guid.NewGuid();
    /// <summary>2026-11-03 是周二。</summary>
    private static readonly DateOnly Tue = new(2026, 11, 3), Sat = new(2026, 11, 7);
    private static readonly TimeSpan? Threshold = new TimeSpan(19, 40, 0);

    private static OvertimeMachineEmployeeDays Person(string name, string[] levels, TimeSpan? threshold, params (DateOnly Date, bool Workday, int[] Minutes)[] days)
    {
        var rule = new MachineRule(TimeSpan.FromHours(19), TimeSpan.FromHours(5), threshold);
        var context = days.ToDictionary(d => d.Date, d => new MachineDayContext(true, d.Workday, Group, rule, true));
        var cards = days.SelectMany(d => d.Minutes.Select(m => (d.Date.AddDays(m / 1440), m % 1440)));
        var employee = new Employee(Guid.NewGuid(), null, name).SetTitle("工程师").CorrectHireDate(new DateOnly(2026, 2, 3));
        return new OvertimeMachineEmployeeDays(employee, string.Join("/", levels), levels, Group, "六组", true,
            OvertimeMachineCalculator.Calculate(cards, d => context.GetValueOrDefault(d) ?? new MachineDayContext(false, false, null, null, true)),
            new Dictionary<Guid, string> { [Group] = "六组", [Other] = "零组" });
    }

    private static int At(int hour, int minute) => hour * 60 + minute;

    private static (Dictionary<string, XElement> Raw, Dictionary<string, XElement> Analysis) Build(OvertimeMachineEmployeeDays[] people, OvertimeMachineTarget? target = null,
        IReadOnlyDictionary<Guid, (int, bool)>? trends = null)
    {
        using var stream = OvertimeMachineWorkbook.Write(Tue, Sat, people, target == null ? new Dictionary<Guid, OvertimeMachineTarget>() : people.ToDictionary(p => p.Employee.Id, _ => target), trends);
        using var zip = new ZipArchive(stream);
        Dictionary<string, XElement> Cells(int sheet)
        {
            using var entry = zip.GetEntry($"xl/worksheets/sheet{sheet}.xml")!.Open();
            return XDocument.Load(entry).Descendants(Main + "c").ToDictionary(c => c.Attribute("r")!.Value);
        }
        return (Cells(1), Cells(2));
    }

    private static string Value(Dictionary<string, XElement> cells, string address)
        => cells.TryGetValue(address, out var c) ? c.Element(Main + "v")?.Value ?? c.Element(Main + "is")?.Value ?? "" : "";
    private static string? Formula(Dictionary<string, XElement> cells, string address) => cells.GetValueOrDefault(address)?.Element(Main + "f")?.Value;
    private static double Clock(Dictionary<string, XElement> cells, string address) => double.Parse(Value(cells, address), System.Globalization.CultureInfo.InvariantCulture) * 1440;

    [Fact]
    public void Columns_are_in_the_hr_order()
    {
        var (raw, analysis) = Build(Array.Empty<OvertimeMachineEmployeeDays>());

        raw.Values.Select(c => c.Value).ShouldBe(new[]
        {
            "时间", "星期", "姓名", "一级部门", "二级部门", "三级部门", "职务", "唯一值", "所属规则", "最早", "最晚", "判定1", "有效时长1", "判定2", "有效时长2", "备注",
            "记录1", "记录2", "记录3", "记录4", "有效时长1（分钟）", "有效时长2（分钟）", "非工作日只打一次卡"
        });
        analysis.Where(c => c.Key.EndsWith('3')).Select(c => (c.Key, c.Value.Value)).ShouldBe(new[]
        {
            ("A3", "一级部门"), ("B3", "二级部门"), ("C3", "三级部门"), ("D3", "姓名"), ("E3", "所属规则"), ("F3", "求和项:有效时长1（分钟）"), ("G3", "求和项:有效时长2（分钟）"),
            ("H3", "有效时长1"), ("I3", "有效时长2"), ("J3", "目标时长"), ("K3", "有效时长1是否达到"), ("L3", "有效时长2是否达到"),
            ("M3", "预计月底时长（推测）"), ("N3", "达标趋势（推测）"), ("R3", "入职时间")
        });
    }

    [Fact]
    public void Raw_row_has_values_and_formulas_with_cached_results()
    {
        var (raw, _) = Build(new[] { Person("甲", new[] { "研发中心", "平台组", "一组", "甲班" }, Threshold, (Tue, true, new[] { At(18, 30), At(25, 52) })) });

        var serial = Tue.ToDateTime(default).ToOADate().ToString();
        (Value(raw, "A2"), Formula(raw, "B2"), Value(raw, "B2"), Value(raw, "C2")).ShouldBe((serial, "TEXT(A2,\"aaaa\")", "星期二", "甲"));
        (Value(raw, "D2"), Value(raw, "E2"), Value(raw, "F2"), Value(raw, "G2")).ShouldBe(("研发中心", "平台组", "一组/甲班", "工程师"));
        (Formula(raw, "H2"), Value(raw, "H2"), Value(raw, "I2")).ShouldBe(("C2&A2", "甲" + serial, "六组"));
        // 最早取起算时刻；次日凌晨的卡大于一天
        Clock(raw, "J2").ShouldBe(At(19, 0), 1e-6);
        Clock(raw, "K2").ShouldBe(At(25, 52), 1e-6);
        (Value(raw, "L2"), Value(raw, "N2"), Value(raw, "P2"), Value(raw, "W2")).ShouldBe(("有效", "有效", "", ""));
        Clock(raw, "M2").ShouldBe(412, 1e-6);
        Clock(raw, "O2").ShouldBe(412, 1e-6);
        Clock(raw, "Q2").ShouldBe(At(18, 30), 1e-6);
        Clock(raw, "R2").ShouldBe(At(25, 52), 1e-6);
        (Formula(raw, "U2"), Value(raw, "U2"), Formula(raw, "V2"), Value(raw, "V2")).ShouldBe(("HOUR(M2)*60+MINUTE(M2)", "412", "HOUR(O2)*60+MINUTE(O2)", "412"));
    }

    [Fact]
    public void Days_below_the_threshold_or_without_overtime_are_invalid_with_blank_durations()
    {
        var (raw, _) = Build(new[]
        {
            Person("甲", new[] { "研发中心" }, Threshold, (Tue, true, new[] { At(19, 30) }), (Tue.AddDays(1), true, new[] { At(18, 0) }),
                (Sat, false, new[] { At(9, 0) }), (Sat.AddDays(1), false, new[] { At(9, 0), At(12, 0) }))
        });

        IEnumerable<string> Column(string c) => Enumerable.Range(2, 4).Select(r => Value(raw, c + r));
        Column("E").ShouldAllBe(v => v == "/");
        Column("L").ShouldBe(new[] { "无效", "无效", "无效", "有效" });
        Column("N").ShouldBe(new[] { "有效", "无效", "无效", "有效" });
        Column("P").ShouldBe(new[] { "", "只有起算前的卡", "非工作日只有一张卡", "非工作日上班" });
        Column("U").ShouldBe(new[] { "0", "0", "0", "180" });
        Column("V").ShouldBe(new[] { "30", "0", "0", "180" });
        Column("W").ShouldBe(new[] { "", "", "✅️", "" });
        Column("M").Take(3).ShouldAllBe(v => v == "");
        // 没算出加班的天，最早是首卡
        Clock(raw, "J3").ShouldBe(At(18, 0), 1e-6);
    }

    [Fact]
    public void Fourth_record_holds_the_remaining_cards()
    {
        var (raw, _) = Build(new[] { Person("甲", new[] { "研发中心" }, null, (Tue, true, new[] { At(18, 0), At(18, 30), At(19, 0), At(21, 5), At(22, 10), At(24, 39) })) });

        Clock(raw, "S2").ShouldBe(At(19, 0), 1e-6);
        Value(raw, "T2").ShouldBe("21:05、22:10、次日 00:39");
    }

    [Fact]
    public void Without_threshold_both_durations_are_the_actual_minutes()
    {
        var (raw, analysis) = Build(new[] { Person("甲", new[] { "研发中心" }, null, (Tue, true, new[] { At(19, 5) }), (Tue.AddDays(1), true, new[] { At(18, 0) })) }, new OvertimeMachineTarget(0.05m, null));

        foreach (var (first, second) in new[] { ("L", "N"), ("M", "O"), ("U", "V") })
            foreach (var row in new[] { 2, 3 }) Value(raw, first + row).ShouldBe(Value(raw, second + row));
        (Value(raw, "L2"), Value(raw, "U2"), Value(raw, "L3"), Value(raw, "U3")).ShouldBe(("有效", "5", "无效", "0"));
        (Value(analysis, "F1"), Value(analysis, "F4"), Value(analysis, "H4"), Value(analysis, "K4"), Value(analysis, "O4"), Value(analysis, "F5")).ShouldBe(("", "5", "0.08", "是", "5", "5"));
    }

    [Fact]
    public void Analysis_groups_people_by_department_and_compares_with_the_target()
    {
        var people = new[]
        {
            Person("丙", new[] { "研发中心", "平台组" }, Threshold, (Tue, true, new[] { At(20, 0) })),
            Person("乙", new[] { "研发中心", "平台组" }, Threshold, (Tue, true, new[] { At(19, 30) }), (Sat, false, new[] { At(9, 0), At(11, 0) })),
            Person("甲", new[] { "财务中心" }, Threshold, (Tue, true, new[] { At(19, 30) })),
            Person("丁", new[] { "研发中心" }, Threshold, (Tue, true, new[] { At(18, 0) }))
        };

        // 乙已达标没有趋势
        var (_, analysis) = Build(people, new OvertimeMachineTarget(16m, new MonthWorkdays(3, 23)),
            new Dictionary<Guid, (int, bool)> { [people[0].Employee.Id] = (1001, true), [people[2].Employee.Id] = (61, false) });

        string Row(int r, string columns) => string.Join("|", columns.Select(c => Value(analysis, c.ToString() + r)));
        // 部门按序数排；与上一行相同的部门不重复写，上级变了下级照写
        new[] { 4, 5, 6, 7, 8 }.Select(r => Row(r, "ABCD")).ShouldBe(new[] { "研发中心|/|/|丁", "|平台组|/|丙", "|||乙", "财务中心|/|/|甲", "总计|||" });
        new[] { 4, 5, 6, 7, 8 }.Select(r => Row(r, "FGHIOP")).ShouldBe(new[] { "0|0|0|0|0|0", "60|60|1|1|60|60", "120|150|2|2.5|120|150", "0|30|0|0.5|0|30", "180|240||||" });
        (Formula(analysis, "J6"), Formula(analysis, "H6"), Formula(analysis, "I6")).ShouldBe(("16/23*3", "ROUND(O6/60,2)", "ROUND(P6/60,2)"));
        double.Parse(Value(analysis, "J6"), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(16d * 3 / 23, 1e-9);
        (Formula(analysis, "K6"), Formula(analysis, "L6")).ShouldBe(("IF(J6=\"\",\"\",IF(H6>=J6,\"是\",\"否\"))", "IF(J6=\"\",\"\",IF(I6>=J6,\"是\",\"否\"))"));
        (Value(analysis, "K6"), Value(analysis, "L6")).ShouldBe(("否", "是"));
        new[] { 5, 6, 7 }.Select(r => Row(r, "MN")).ShouldBe(new[] { "16.68|预计达到", "|", "1.02|预计达不到" });
        Value(analysis, "R6").ShouldBe(new DateTime(2026, 2, 3).ToOADate().ToString());
        (Value(analysis, "F1"), Value(analysis, "G1")).ShouldBe(("六组：最晚打卡 19:40 及以后有效", "六组：19:00 起算"));
    }

    [Theory]
    [InlineData("2026-11-01", "2026-11-14", "弹性时长统计2026.11.1-11.14.xlsx")]
    [InlineData("2026-12-21", "2027-01-20", "弹性时长统计2026.12.21-2027.1.20.xlsx")]
    public void File_name_carries_the_range(string from, string to, string expected)
        => OvertimeMachineWorkbook.FileName(DateOnly.Parse(from), DateOnly.Parse(to)).ShouldBe(expected);
}
