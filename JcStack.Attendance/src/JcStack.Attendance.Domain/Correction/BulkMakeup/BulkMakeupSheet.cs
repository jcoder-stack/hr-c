using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using JcStack.Attendance.Request;
using Volo.Abp;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>批量补卡表里的一行；<see cref="Row"/> 是 Excel 行号（表头是第 1 行）。格子保留读到的原值，时间与日期的认法见 <see cref="BulkMakeupTime"/>。</summary>
public sealed record BulkMakeupRow(int Row, string Account, object? Date, IReadOnlyList<BulkMakeupCell> Cards, object? CountAsMakeup, string Remark);

public sealed record BulkMakeupCell(int Segment, PunchType Side, object? Value)
{
    public string Column => BulkMakeupSheet.CardColumn(Segment, Side);
}

/// <param name="Who">谁填。</param>
public sealed record BulkMakeupNote(string Column, string Who, string Required, string Text);

/// <summary>批量补卡表的版式：列名、格子写法、预填与「填写说明」只在这里定义，导出与解析都引用它。</summary>
public static class BulkMakeupSheet
{
    public const string SheetName = "批量补卡";
    public const string NotesSheetName = "填写说明";

    public const string Account = "企微账号";
    public const string Name = "姓名";
    public const string Department = "部门";
    public const string Group = "考勤组";
    public const string Date = "日期";
    public const string Weekday = "星期";
    public const string Shift = "班次";
    public const string Category = "缺卡分类";
    public const string MissingCards = "缺的卡";
    public const string Unwritten = "企微接口里未写入的卡";
    public const string Requests = "请假外出出差";
    public const string Pending = "审批中单据";
    public const string CountAsMakeup = "计入补卡次数";
    public const string Remark = "备注";

    public const string Yes = "是";
    public const string No = "否";
    public const string NotNeeded = "不需要";
    public const string PunchedPrefix = "已打";
    public const string NextDay = "次日";
    public const string Nothing = "—";
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>卡列之前的系统列，顺序即列序。</summary>
    public static readonly IReadOnlyList<string> LeadingColumns = new[] { Account, Name, Department, Group, Date, Weekday, Shift, Category, MissingCards, Unwritten, Requests, Pending };

    private static readonly Regex CardColumnPattern = new(@"^第(\d+)段(上班|下班)$", RegexOptions.Compiled);

    public static string SideName(PunchType side) => side == PunchType.CheckIn ? "上班" : "下班";

    public static string CardColumn(int segment, PunchType side) => $"第{segment}段{SideName(side)}";

    public static List<string> Headers(int segments)
    {
        var headers = LeadingColumns.ToList();
        for (var s = 1; s <= segments; s++) headers.AddRange(new[] { CardColumn(s, PunchType.CheckIn), CardColumn(s, PunchType.CheckOut) });
        headers.Add(CountAsMakeup);
        headers.Add(Remark);
        return headers;
    }

    public static string CategoryName(BulkMakeupCategory category) => category switch
    {
        BulkMakeupCategory.WeComNoRecord => "企微无打卡记录",
        BulkMakeupCategory.AllMissing => "全天缺卡",
        BulkMakeupCategory.MissingCheckIn => "缺上班卡",
        _ => "缺下班卡"
    };

    /// <summary>导出时按分类预填的计入补卡次数与备注，用户 2026-11-27 定：企微丢卡不是员工的原因，不计入补卡次数。
    /// 这是文件内容，导入不读这里：留空的计入补卡次数按「否」。</summary>
    public static (string? CountAsMakeup, string? Remark) Prefill(BulkMakeupCategory category)
        => category == BulkMakeupCategory.WeComNoRecord ? (No, "企微丢失卡") : (null, null);

    /// <summary>这一天的时刻写 HH:mm，次日写「次日 HH:mm」，再往后写完整日期时间。</summary>
    public static string TimeText(DateTime local, DateOnly date)
    {
        var day = DateOnly.FromDateTime(local);
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return day == date ? time : day == date.AddDays(1) ? $"{NextDay} {time}" : local.ToString($"{DateFormat} HH:mm", CultureInfo.InvariantCulture);
    }

    public static string PunchedText(DateTime local, DateOnly date) => $"{PunchedPrefix} {TimeText(local, date)}";

    /// <summary>如「2 张：上班 08:30、下班 17:30」。</summary>
    public static string MissingText(MissingCardDay day)
    {
        var missing = day.Missing.ToList();
        return $"{missing.Count} 张：" + string.Join("、", missing.Select(c => $"{SideName(c.Side)} {TimeText(c.ExpectedLocal, day.Date)}"));
    }

    public static string WeekdayName(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => "周一", DayOfWeek.Tuesday => "周二", DayOfWeek.Wednesday => "周三", DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五", DayOfWeek.Saturday => "周六", _ => "周日"
    };

    public static readonly IReadOnlyList<BulkMakeupNote> Notes = new[]
    {
        new BulkMakeupNote($"{Account} / {Date}", "系统", Nothing, "导入按这两列认人认天，不要改，也不要自己加行；同一账号同一日期只能有一行。"),
        new BulkMakeupNote($"{Name} / {Department} / {Group} / {Weekday} / {Shift}", "系统", Nothing, "仅供核对，导入不读。"),
        new BulkMakeupNote(Category, "系统", Nothing,
            $"{CategoryName(BulkMakeupCategory.WeComNoRecord)}：企微日报没有这一天，不是本人忘打卡；{CategoryName(BulkMakeupCategory.AllMissing)}：当天一张卡都没有；"
            + $"{CategoryName(BulkMakeupCategory.MissingCheckIn)} / {CategoryName(BulkMakeupCategory.MissingCheckOut)}：只缺部分卡。一天只归一类，按这个顺序取第一个符合的。"),
        new BulkMakeupNote(MissingCards, "系统", Nothing, $"按顺序列出这一天缺的每张卡和应打时间，跨零点的写「{NextDay} HH:mm」。"),
        new BulkMakeupNote(Unwritten, "系统", Nothing,
            $"仅「{CategoryName(BulkMakeupCategory.WeComNoRecord)}」有：企微接口里有、但因日报缺失没进核算的卡，可照抄。其他分类为「{Nothing}」。"),
        new BulkMakeupNote(Requests, "系统", Nothing,
            $"这一天核算采用了的已通过请假、外出、出差，如「事假 15:00–17:30」，没有写「{Nothing}」。有单的天，缺的卡可能是请假外出前后忘了打离岗卡或回岗卡，"
            + $"「{CountAsMakeup}」由 HR 决定。"),
        new BulkMakeupNote(Pending, "系统", Nothing, $"覆盖这一天、还在审批中的请假、外出、出差、补卡，如「请假、补卡」，没有写「{Nothing}」。审批中的单不参与核算，批下来这天的缺卡可能就不用补了。"),
        new BulkMakeupNote($"{CardColumn(1, PunchType.CheckIn)} … {CardColumn(1, PunchType.CheckOut)} …", "HR", No,
            $"黄色空格是缺的卡，填实际打卡时间：「HH:mm」（如 08:51）表示这一天；跨零点写「{NextDay} HH:mm」（如 {NextDay} 08:06）；"
            + $"也可写完整日期时间「{DateFormat} HH:mm」，但只能是这一天或次日。带秒的（08:51:30）舍去秒。留空 = 不补。"
            + $"绿色「{PunchedPrefix} HH:mm」是已有的卡，灰色「{NotNeeded}」是这一段不用打这张卡，这两种格子不要改。列数按导出里最多的段数生成。"),
        new BulkMakeupNote(CountAsMakeup, "系统预填 / HR 可改", No,
            $"填「{Yes}」或「{No}」，可从下拉里选。按分类预填：{CategoryName(BulkMakeupCategory.WeComNoRecord)}预填「{Prefill(BulkMakeupCategory.WeComNoRecord).CountAsMakeup}」（不是员工的原因）；"
            + $"其他分类留空，由 HR 填。留空按「{No}」。对这一行补的所有卡都生效。"),
        new BulkMakeupNote(Remark, "系统预填 / HR 可改", "补了卡就必填",
            $"{CategoryName(BulkMakeupCategory.WeComNoRecord)}预填「{Prefill(BulkMakeupCategory.WeComNoRecord).Remark}」；其他分类由 HR 写原因（忘打卡、设备故障等）。"
            + $"至少 {AttendanceConsts.MinCorrectionReasonLength} 个字，作为补卡纠正的原因。"),
        new BulkMakeupNote("导入后", "", "",
            "每填一个时间生成一条「补卡」纠正（来源：人工），上班 / 下班按所在列记，计入补卡次数与原因取这一行的值，可在纠正里逐条撤销。"
            + "补的卡记在打卡时刻所在的日期，次日的卡由核算按归属窗口归回前一天的班。导入完成后系统按人重算这些天。"),
        new BulkMakeupNote("有错时", "", "",
            "导入前先预览，逐行列出问题：账号认不出或同一人同一天有两行、日期不在所选周期内、时间写法不对或不是这一天和次日、"
            + $"改了「{PunchedPrefix}」或「{NotNeeded}」的格子、补了卡但备注不足 {AttendanceConsts.MinCorrectionReasonLength} 个字、计入补卡次数不是「{Yes}」「{No}」或空。"
            + "有任何一处错误整份不导入，改好后重新上传。"),
        new BulkMakeupNote("导出后情况变了", "", "",
            "导出之后这张卡已经补上、这一天已不再缺这张卡或已经确认，或者这个人这一分钟已有卡：这个时间跳过，在预览里列出原因，不算错误，不用改文件。")
    };

    /// <summary>按表头认列，列序可以挪；缺了导入要读的列就整份读不了。全空的行跳过。</summary>
    public static List<BulkMakeupRow> Parse(IReadOnlyList<IReadOnlyList<object?>> grid)
    {
        if (grid.Count == 0) throw Invalid("没有表头");
        var header = grid[0].Select(v => Text(v)).ToList();
        int Require(string name) => header.IndexOf(name) is var i and >= 0 ? i : throw Invalid($"找不到「{name}」列");
        var account = Require(Account);
        var date = Require(Date);
        var count = Require(CountAsMakeup);
        var remark = Require(Remark);
        var cards = header.Select((h, i) => (Match: CardColumnPattern.Match(h), Index: i)).Where(x => x.Match.Success)
            .Select(x => (Segment: int.Parse(x.Match.Groups[1].Value, CultureInfo.InvariantCulture), Side: x.Match.Groups[2].Value == "上班" ? PunchType.CheckIn : PunchType.CheckOut, x.Index))
            .ToList();
        if (cards.Count == 0) throw Invalid($"找不到「{CardColumn(1, PunchType.CheckIn)}」这类打卡列");
        if (cards.GroupBy(c => (c.Segment, c.Side)).Any(g => g.Count() > 1)) throw Invalid("打卡列重复");

        var rows = new List<BulkMakeupRow>();
        for (var r = 1; r < grid.Count; r++)
        {
            var row = grid[r];
            if (row.All(v => Text(v).Length == 0)) continue;
            object? At(int i) => i < row.Count ? row[i] : null;
            rows.Add(new BulkMakeupRow(r + 1, Text(At(account)), At(date), cards.Select(c => new BulkMakeupCell(c.Segment, c.Side, At(c.Index))).ToList(), At(count), Text(At(remark))));
        }
        return rows;
    }

    internal static string Text(object? value) => value switch
    {
        null => string.Empty,
        string s => s.Trim(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty
    };

    private static BusinessException Invalid(string reason) => new BusinessException(AttendanceErrorCodes.BulkMakeupSheetInvalid).WithData("Reason", reason);
}
