using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class ScheduleTemplateFormat_Tests
{
    private static Dictionary<string, object?> Row(string? account, string? from, string? to, string? group = null, string? shift = null, string? remark = null)
        => new()
        {
            [ScheduleTemplateFormat.ColAccount] = account,
            [ScheduleTemplateFormat.ColName] = null,
            [ScheduleTemplateFormat.ColFrom] = from,
            [ScheduleTemplateFormat.ColTo] = to,
            [ScheduleTemplateFormat.ColGroup] = group,
            [ScheduleTemplateFormat.ColShift] = shift,
            [ScheduleTemplateFormat.ColRemark] = remark
        };

    [Fact]
    public void Should_Parse_Rows_And_Report_Bad_Account_Date_And_Reversed_Range()
    {
        using var stream = TemplateWorkbook.Build(ScheduleTemplateFormat.Sheet,
            Row("E001", "2026-09-01", "2026-09-30", group: "夜班组"),
            Row("E002", "2026/9/1", "2026/9/3", shift: ScheduleTemplateFormat.RestDayText, remark: "调休"),
            Row(null, "2026-09-01", "2026-09-02"),
            Row("E003", "下周一", "2026-09-02"),
            Row("E004", "2026-09-05", "2026-09-01"));

        var result = new ScheduleTemplateFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Rows.Count.ShouldBe(2);
        var first = result.Rows[0];
        first.From.ShouldBe(new DateOnly(2026, 9, 1)); first.To.ShouldBe(new DateOnly(2026, 9, 30));
        first.GroupText.ShouldBe("夜班组"); first.ShiftText.ShouldBeNull();
        var second = result.Rows[1];
        second.ShiftText.ShouldBe(ScheduleTemplateFormat.RestDayText); second.Remark.ShouldBe("调休");

        result.Errors.Select(e => e.EmployeeExternalId).ShouldBe(new[] { null, "E003", "E004" });
        result.Errors[1].Message.ShouldContain(ScheduleTemplateFormat.ColFrom);
    }
}
