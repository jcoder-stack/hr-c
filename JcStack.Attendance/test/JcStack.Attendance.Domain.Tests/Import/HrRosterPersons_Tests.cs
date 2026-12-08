using System;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class HrRosterPersons_Tests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static HrRosterRow Row(int no, string name, DateOnly hire, DateOnly? leave = null)
        => new(no, null, name, null, null, Array.Empty<string>(), null, null, "考勤组2", hire, leave);

    [Fact]
    public void Single_Row_Is_One_Span()
    {
        var p = HrRosterPersons.Group(new[] { Row(1, "甲", D(2025, 1, 1)) }).Persons.ShouldHaveSingleItem();
        p.Spans.ShouldBe(new[] { new RosterSpan(D(2025, 1, 1), null) });
        p.MergedRowNos.ShouldBeEmpty();
    }

    [Fact]
    public void Leave_Then_Rehire_In_The_Same_Month_Is_Two_Spans()   // 情况 8
    {
        var p = HrRosterPersons.Group(new[] { Row(1, "甲", D(2024, 1, 1), D(2026, 9, 5)), Row(2, "甲", D(2026, 9, 15)) }).Persons.Single();
        p.Spans.ShouldBe(new[] { new RosterSpan(D(2024, 1, 1), D(2026, 9, 5)), new RosterSpan(D(2026, 9, 15), null) });
        p.ProfileRow.RowNo.ShouldBe(2);
        p.MergedRowNos.ShouldBeEmpty();
    }

    [Fact]
    public void Overlapping_Open_And_Closed_Rows_Merge_Into_A_Leave_Using_The_Closed_Rows_Hire_Date()   // 情况 9
    {
        var p = HrRosterPersons.Group(new[] { Row(1, "甲", D(2024, 1, 1)), Row(2, "甲", D(2024, 3, 1), D(2026, 9, 20)) }).Persons.Single();
        p.Spans.ShouldBe(new[] { new RosterSpan(D(2024, 3, 1), D(2026, 9, 20)) });
        p.MergedRowNos.ShouldBe(new[] { 1, 2 });
    }

    [Fact]
    public void Overlapping_Closed_Rows_Take_The_Later_Leave_Date()   // 情况 10，重叠
    {
        var p = HrRosterPersons.Group(new[] { Row(1, "甲", D(2024, 1, 1), D(2026, 9, 10)), Row(2, "甲", D(2024, 2, 1), D(2026, 9, 20)) }).Persons.Single();
        p.Spans.ShouldBe(new[] { new RosterSpan(D(2024, 2, 1), D(2026, 9, 20)) });
    }

    [Fact]
    public void Disjoint_Closed_Rows_Are_Two_Spans()   // 情况 10，不重叠
    {
        var p = HrRosterPersons.Group(new[] { Row(1, "甲", D(2026, 9, 15), D(2026, 9, 28)), Row(2, "甲", D(2024, 1, 1), D(2026, 9, 5)) }).Persons.Single();
        p.Spans.ShouldBe(new[] { new RosterSpan(D(2024, 1, 1), D(2026, 9, 5)), new RosterSpan(D(2026, 9, 15), D(2026, 9, 28)) });
        p.ProfileRow.RowNo.ShouldBe(1);
    }

    [Fact]
    public void Two_Open_Rows_Are_Reported_And_Produce_No_Person()   // 情况 11
    {
        var g = HrRosterPersons.Group(new[] { Row(3, "甲", D(2024, 1, 1)), Row(7, "甲", D(2026, 9, 1)), Row(9, "乙", D(2025, 1, 1)) });
        g.OpenRowsSharingName.ShouldHaveSingleItem().RowNos.ShouldBe(new[] { 3, 7 });
        g.Persons.Select(p => p.Name).ShouldBe(new[] { "乙" });
    }

    [Fact]
    public void Three_Rows_Merge_The_Overlap_And_Keep_The_Disjoint_One()
    {
        var p = HrRosterPersons.Group(new[]
        {
            Row(1, "甲", D(2024, 1, 1), D(2026, 9, 5)),
            Row(2, "甲", D(2024, 1, 1), D(2026, 9, 5)),
            Row(3, "甲", D(2026, 9, 15))
        }).Persons.Single();
        p.Spans.ShouldBe(new[] { new RosterSpan(D(2024, 1, 1), D(2026, 9, 5)), new RosterSpan(D(2026, 9, 15), null) });
        p.MergedRowNos.ShouldBe(new[] { 1, 2 });
    }
}
