using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>对话里按条目补卡没写第几段时落到哪一段：落错段就是把卡补到另一张卡上。</summary>
public class BulkMakeupEntries_Tests
{
    private static readonly DateOnly Date = new(2026, 11, 4);
    private static readonly Guid Single = Guid.NewGuid();
    private static readonly Guid Double = Guid.NewGuid();
    private static readonly Dictionary<string, Guid> Accounts = new() { ["single"] = Single, ["double"] = Double };

    private static DateTime At(int h) => Date.ToDateTime(new TimeOnly(h, 0));

    /// <summary>single：一段班两张都缺；double：两段班，上班两张都缺、下班只缺第 2 段。</summary>
    private static readonly Dictionary<(Guid, DateOnly), MissingCardDay> Listed = new()
    {
        [(Single, Date)] = new MissingCardDay(Single, Date, null, null, BulkMakeupCategory.AllMissing, new[]
        {
            new MakeupCard(1, PunchType.CheckIn, MakeupCardState.Missing, At(8), null),
            new MakeupCard(1, PunchType.CheckOut, MakeupCardState.Missing, At(17), null)
        }),
        [(Double, Date)] = new MissingCardDay(Double, Date, null, null, BulkMakeupCategory.MissingCheckIn, new[]
        {
            new MakeupCard(1, PunchType.CheckIn, MakeupCardState.Missing, At(8), null),
            new MakeupCard(1, PunchType.CheckOut, MakeupCardState.Punched, At(12), At(12)),
            new MakeupCard(2, PunchType.CheckIn, MakeupCardState.Missing, At(13), null),
            new MakeupCard(2, PunchType.CheckOut, MakeupCardState.Missing, At(17), null)
        })
    };

    [Theory]
    [InlineData("single", PunchType.CheckOut, 1)]
    [InlineData("double", PunchType.CheckOut, 2)]
    [InlineData("double", PunchType.CheckIn, null)]
    [InlineData("unlisted", PunchType.CheckIn, 1)]
    public void Segment_left_out_goes_to_the_only_missing_card_on_that_side(string account, PunchType side, int? expected)
    {
        var (rows, errors) = BulkMakeupEntries.ToRows(new[] { new BulkMakeupEntry(account, Date, new[] { new BulkMakeupEntryCard(null, side, "08:00") }, null, "员工忘打卡") }, Accounts, Listed);

        if (expected == null)
        {
            rows.ShouldBeEmpty();
            errors.Single().Kind.ShouldBe(BulkMakeupErrorKind.AmbiguousSegment);
        }
        else
        {
            errors.ShouldBeEmpty();
            rows.Single().Cards.Single().Segment.ShouldBe(expected.Value);
        }
    }

    [Fact]
    public void Same_card_twice_in_one_entry_is_an_error()
    {
        var (rows, errors) = BulkMakeupEntries.ToRows(new[]
        {
            new BulkMakeupEntry("single", Date, new[] { new BulkMakeupEntryCard(null, PunchType.CheckIn, "08:00"), new BulkMakeupEntryCard(1, PunchType.CheckIn, "08:05") }, null, "员工忘打卡")
        }, Accounts, Listed);

        rows.ShouldBeEmpty();
        errors.Single().Kind.ShouldBe(BulkMakeupErrorKind.DuplicateCard);
    }
}
