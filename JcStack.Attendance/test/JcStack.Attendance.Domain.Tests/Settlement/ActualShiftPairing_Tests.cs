using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>按实际打卡配对、按排班贴日 / 夜标签：下班卡配之前最近的上班卡，一对卡不满 24 小时，夜班后半段以排班归属窗口为界。</summary>
public class ActualShiftPairing_Tests
{
    /// <summary>"07-14" → "02:11下 03:48上"：2026 年那天的卡，Key 取本地时刻，同一时刻在两天出现即同一张卡。</summary>
    private static (List<PairingPunch> Punches, List<DateOnly> Days) Month(params (string Day, string Text)[] map)
    {
        var punches = new List<PairingPunch>();
        var days = new List<DateOnly>();
        foreach (var (md, text) in map)
        {
            var date = Date(md);
            days.Add(date);
            punches.AddRange(Punches(md + " " + text));
        }
        return (punches, days);
    }

    /// <summary>"07-21 08:55上 07-22 00:00下"：日期记号之后的卡都落在那一天。</summary>
    private static List<PairingPunch> Punches(string text)
    {
        var punches = new List<PairingPunch>();
        var date = default(DateOnly);
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token[2] == '-') { date = Date(token); continue; }
            var at = date.ToDateTime(TimeOnly.ParseExact(token[..5], "HH:mm", CultureInfo.InvariantCulture));
            punches.Add(new PairingPunch(at.ToString("s"), at, token.EndsWith("上") ? PunchType.CheckIn : PunchType.CheckOut, false));
        }
        return punches;
    }

    /// <summary>
    /// "07-21 白; 07-22 休!"。白：工作日、不跨零点、窗口 04:00 至次日 04:00；夜：工作日、跨零点、窗口 09:00 至次日 09:00；
    /// 自由：自由打卡班、窗口 04:00 至次日 04:00；休：休息日、窗口 04:00 至次日 04:00；休0：休息日、自然日窗口 00:00 至次日 00:00；
    /// 末尾 ! 为后端判了班次与打卡不符。没写的日子没有排班行。
    /// </summary>
    private static List<PairingDay> Days(string text) => text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(item => item.Split(' ')).Select(x => Day(Date(x[0]), x[1])).ToList();

    private static PairingDay Day(DateOnly date, string kind)
    {
        var mismatch = kind.EndsWith('!');
        kind = kind.TrimEnd('!');
        var start = date.ToDateTime(new TimeOnly(kind switch { "夜" => 9, "休0" => 0, _ => 4 }, 0));
        return new PairingDay(date, start, start.AddDays(1), kind is "白" or "夜" or "自由",
            kind switch { "白" => false, "夜" => true, _ => null }, mismatch, kind == "自由");
    }

    private static DateOnly Date(string md) => DateOnly.ParseExact($"2026-{md}", "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static IReadOnlyDictionary<DateOnly, ActualShift> Pair((List<PairingPunch> Punches, List<DateOnly> Days) m, string from)
        => ActualShiftPairing.Pair(m.Punches, m.Days.Select(d => Day(d, "休")).ToList(), Date(from));

    private static ActualShift At(IReadOnlyDictionary<DateOnly, ActualShift> shifts, string md) => shifts[Date(md)];

    private static string Span(ActualShift s) => s.Start == null ? "" : $"{s.Start:HH:mm}–{s.End:HH:mm}+{(s.End!.Value.Date - s.Start.Value.Date).Days}";

    private static string Label(ActualShift s) => s.Label switch { ActualShiftLabel.Day => "日", ActualShiftLabel.Night => "夜", _ => "-" };

    [Theory]
    [InlineData("emp20 9/9：排白班加班过零点仍是日班", "09-09 08:55上 09-10 01:39下", "09-09 白; 09-10 白", "09-09", "日", "08:55–01:39+1", "")]
    [InlineData("emp11 7/21：加班到零点", "07-21 08:55上 07-22 00:00下 08:51上 23:34下", "07-21 白; 07-22 白", "07-21", "日", "08:55–00:00+1", "")]
    [InlineData("emp11 7/22：第二天自己窗口里的白班不并进前一天", "07-21 08:55上 07-22 00:00下 08:51上 23:34下", "07-21 白; 07-22 白", "07-22", "日", "08:51–23:34+0", "")]
    [InlineData("四段夜班：后半段的上班卡仍在前一晚窗口里，并入前一晚", "07-01 20:00上 07-02 00:00下 01:00上 08:00下", "07-01 夜; 07-02 夜", "07-01", "夜", "20:00–08:00+1", "")]
    [InlineData("四段夜班的次日只有后半段，不标", "07-01 20:00上 07-02 00:00下 01:00上 08:00下", "07-01 夜; 07-02 夜", "07-02", "-", "", "")]
    [InlineData("emp07 8/8→8/13：隔了五天的上下班卡不配对", "08-08 08:39上 08-13 22:00下", "08-08 白; 08-13 白", "08-08", "-", "", "08:39")]
    [InlineData("emp07 8/13：下班卡同样未配对", "08-08 08:39上 08-13 22:00下", "08-08 白; 08-13 白", "08-13", "-", "", "22:00")]
    [InlineData("整 24 小时不算一对", "07-05 20:09上 07-06 20:09下", "07-05 休; 07-06 休", "07-05", "-", "", "20:09")]
    [InlineData("不满 24 小时仍是一对", "07-05 20:09上 07-06 20:08下", "07-05 休; 07-06 休", "07-05", "夜", "20:09–20:08+1", "")]
    [InlineData("emp01 7/13：排白班、判了不符，按跨零点标夜", "07-13 19:40上 07-14 08:07下", "07-13 白!; 07-14 白!", "07-13", "夜", "19:40–08:07+1", "")]
    [InlineData("休息日来上夜班，按跨零点标夜", "07-19 19:40上 07-20 08:07下", "07-19 休; 07-20 白", "07-19", "夜", "19:40–08:07+1", "")]
    [InlineData("休息日接夜班：休息日窗口到零点就止，后半夜整串仍归休息日", "09-06 19:47上 09-07 02:01下 03:02上 08:05下", "09-06 休0; 09-07 夜", "09-06", "夜", "19:47–08:05+1", "")]
    [InlineData("休息日接白班：后半段上班卡早于白班窗口，仍归休息日", "09-06 19:47上 09-07 02:01下 03:02上 08:05下", "09-06 休0; 09-07 白", "09-06", "夜", "19:47–08:05+1", "")]
    [InlineData("休息日接休息日：后半段在次日自己的窗口里，归次日", "09-05 19:47上 09-06 02:01下 03:02上 08:05下", "09-05 休0; 09-06 休0", "09-06", "日", "03:02–08:05+0", "")]
    [InlineData("emp14 9/21：自由打卡班按首末卡，不论企微贴的上下", "09-21 07:39上 08:38下 20:35上", "09-21 自由", "09-21", "日", "07:39–20:35+0", "")]
    [InlineData("emp21 9/22：自由打卡班首末卡跨零点标夜", "09-22 08:25上 09-23 01:13上", "09-22 自由; 09-23 自由", "09-22", "夜", "08:25–01:13+1", "")]
    public void Pairs_and_labels_follow_the_schedule(string scenario, string punches, string days, string date, string label, string span, string unpaired)
    {
        var shift = ActualShiftPairing.Pair(Punches(punches), Days(days), Date(days[..5]))[Date(date)];
        (Label(shift), Span(shift), string.Join(" ", shift.Unpaired.Select(p => p.AtLocal.ToString("HH:mm"))))
            .ShouldBe((label, span, unpaired), scenario);
    }

    [Fact]
    public void Night_pairs_cross_midnight_belong_to_the_check_in_day_and_absorb_the_tail()
    {
        var shifts = Pair(Month(("07-13", "02:10下 03:31上 19:51上"), ("07-14", "02:11下 03:48上 08:07下 19:49上"), ("07-15", "02:06下 03:23上 08:16下 19:45上")), "07-13");
        At(shifts, "07-14").Label.ShouldBe(ActualShiftLabel.Night);
        Span(At(shifts, "07-14")).ShouldBe("19:49–08:16+1");
    }

    [Fact]
    public void The_morning_after_a_night_is_not_a_day_shift()
    {
        var shifts = Pair(Month(("07-18", "02:10下 03:32上 08:09下 19:40上"), ("07-19", "02:12下 03:15上 08:03下")), "07-18");
        At(shifts, "07-19").Label.ShouldBeNull();
        At(shifts, "07-18").End!.Value.ToString("HH:mm").ShouldBe("08:03");
    }

    [Fact]
    public void Two_check_ins_pair_the_nearest_and_leave_the_other_unpaired()
    {
        var day = At(Pair(Month(("07-20", "08:00上 08:30上 20:02下")), "07-20"), "07-20");
        day.Label.ShouldBe(ActualShiftLabel.Day);
        day.Start!.Value.ToString("HH:mm").ShouldBe("08:30");
        day.Unpaired.Select(p => p.AtLocal.ToString("HH:mm")).ShouldBe(new[] { "08:00" });
    }

    [Fact]
    public void A_lone_check_in_on_a_rest_day_is_unpaired_and_unlabelled()
    {
        var shifts = Pair(Month(("07-04", "02:15下 03:50上 08:03下 19:50上"), ("07-05", "02:19下 03:42上 08:08下 20:09上"), ("07-06", "19:45上"), ("07-07", "02:01下 03:04上 08:06下 19:55上")), "07-04");
        At(shifts, "07-05").Label.ShouldBeNull();
        At(shifts, "07-05").Unpaired.Select(p => p.AtLocal.ToString("HH:mm")).ShouldBe(new[] { "20:09" });
        At(shifts, "07-06").Label.ShouldBe(ActualShiftLabel.Night);
    }

    [Fact]
    public void Last_months_night_tail_on_the_first_day_is_neither_unpaired_nor_a_day_shift()
    {
        var shifts = Pair(Month(("07-01", "02:06下 03:51上 08:04下 19:46上"), ("07-02", "02:06下")), "07-01");
        At(shifts, "07-01").Label.ShouldBe(ActualShiftLabel.Night);
        At(shifts, "07-01").Unpaired.ShouldBeEmpty();
        Span(At(shifts, "07-01")).ShouldBe("19:46–02:06+1");
    }

    [Fact]
    public void The_same_punch_in_two_days_counts_once_and_any_excluded_copy_excludes_it()
    {
        var plain = Pair(Month(("07-13", "19:51上"), ("07-14", "02:11下 03:48上 08:07下")), "07-13");
        var (punches, days) = Month(("07-13", "19:51上"), ("07-14", "02:11下 03:48上 08:07下"));
        punches.Add(punches.Single(p => p.AtLocal.ToString("HH:mm") == "08:07"));
        At(Pair((punches, days), "07-13"), "07-13").ShouldBeEquivalentTo(At(plain, "07-13"));

        var (p2, d2) = Month(("07-13", "19:51上"), ("07-14", "02:11下 08:00上 17:00下"));
        var tail = p2.Single(p => p.AtLocal.ToString("HH:mm") == "02:11");
        p2.Add(tail with { Excluded = true });
        var shifts = Pair((p2, d2), "07-13");
        At(shifts, "07-13").Label.ShouldBeNull();
        At(shifts, "07-14").Label.ShouldBe(ActualShiftLabel.Day);
    }

    [Fact]
    public void Punches_without_a_side_are_listed_as_unpaired()
    {
        var (punches, days) = Month(("07-14", "08:00上 19:00下"));
        punches.Add(new PairingPunch("manual", new DateTime(2026, 7, 14, 18, 0, 0), null, false));
        var day = At(Pair((punches, days), "07-14"), "07-14");
        day.Label.ShouldBe(ActualShiftLabel.Day);
        day.Unpaired.ShouldHaveSingleItem().Side.ShouldBeNull();
    }
}
