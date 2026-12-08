using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction.BulkMakeup;
using Volo.Abp;

namespace JcStack.Attendance.Correction.BulkExcuse;

/// <summary>批量豁免旷工表里的一行；<see cref="Row"/> 是 Excel 行号（表头是第 1 行）。日期格保留读到的原值，认法同补卡表。</summary>
public sealed record BulkExcuseRow(int Row, string Account, object? Date, object? Confirm, string Remark);

/// <summary>批量豁免旷工表的版式：列名、格子写法与「填写说明」只在这里定义，导出与解析都引用它。</summary>
public static class BulkExcuseSheet
{
    public const string SheetName = "批量豁免旷工";
    public const string NotesSheetName = BulkMakeupSheet.NotesSheetName;

    public const string Account = BulkMakeupSheet.Account;
    public const string Name = BulkMakeupSheet.Name;
    public const string Department = BulkMakeupSheet.Department;
    public const string Group = BulkMakeupSheet.Group;
    public const string Date = BulkMakeupSheet.Date;
    public const string Weekday = BulkMakeupSheet.Weekday;
    public const string Shift = BulkMakeupSheet.Shift;
    public const string Absent = "旷工";
    public const string OtherIssues = "其他异常";
    public const string Punches = "打卡";
    public const string Requests = "请假外出出差";
    public const string Pending = "审批中单据";
    public const string WorkNow = "现在工时";
    public const string WorkAfter = "豁免后工时";
    public const string Confirm = "确认豁免";
    public const string Remark = BulkMakeupSheet.Remark;

    public const string Yes = BulkMakeupSheet.Yes;
    public const string Nothing = BulkMakeupSheet.Nothing;
    public const string NoPunch = "无";
    public const string WeComNoRecord = "企微无记录";

    /// <summary>系统列，顺序即列序；之后是 HR 填的「确认豁免」「备注」。</summary>
    public static readonly IReadOnlyList<string> SystemColumns = new[]
        { Account, Name, Department, Group, Date, Weekday, Shift, Absent, OtherIssues, Punches, Requests, Pending, WorkNow, WorkAfter };

    public static IReadOnlyList<string> Headers { get; } = SystemColumns.Append(Confirm).Append(Remark).ToList();

    /// <summary>「8 小时」「2 小时 30 分」「30 分」，0 写「0」。</summary>
    public static string DurationText(int minutes)
    {
        if (minutes <= 0) return "0";
        var (hours, rest) = (minutes / 60, minutes % 60);
        return hours == 0 ? $"{rest} 分" : rest == 0 ? $"{hours} 小时" : $"{hours} 小时 {rest} 分";
    }

    /// <summary>旷工之外这天还有的异常：迟到、早退、缺卡、企微无记录，没有写「—」。只供核对，导入不随之豁免。</summary>
    public static string OtherIssuesText(DayFigures figures, bool weComNoRecord)
    {
        var parts = new List<string>();
        if (figures.IssueFlags.HasFlag(AttendanceIssueFlags.Late)) parts.Add($"迟到 {DurationText(figures.LateMinutes)}");
        if (figures.IssueFlags.HasFlag(AttendanceIssueFlags.EarlyLeave)) parts.Add($"早退 {DurationText(figures.EarlyLeaveMinutes)}");
        if ((figures.IssueFlags & (AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut)) != AttendanceIssueFlags.None) parts.Add("缺卡");
        if (weComNoRecord) parts.Add(WeComNoRecord);
        return parts.Count == 0 ? Nothing : string.Join("、", parts);
    }

    public static readonly IReadOnlyList<BulkMakeupNote> Notes = new[]
    {
        new BulkMakeupNote($"{Account} / {Date}", "系统", Nothing, "导入按这两列认人认天，不要改，也不要自己加行；同一账号同一日期只能有一行。"),
        new BulkMakeupNote($"{Name} / {Department} / {Group} / {Weekday} / {Shift}", "系统", Nothing, "仅供核对，导入不读。"),
        new BulkMakeupNote(Absent, "系统", Nothing, "这天现在记的旷工时长。"),
        new BulkMakeupNote(OtherIssues, "系统", Nothing,
            $"这天旷工之外的异常：迟到、早退、缺卡、{WeComNoRecord}，没有写「{Nothing}」。批量豁免只豁免旷工，迟到早退不随之豁免，要豁免请在个人日历里逐天做。"),
        new BulkMakeupNote(Punches, "系统", Nothing, $"这天归属的卡，按时间顺序；跨零点的写「{BulkMakeupSheet.NextDay} HH:mm」，一张都没有写「{NoPunch}」。"),
        new BulkMakeupNote(Requests, "系统", Nothing, $"覆盖这天的已通过请假、外出、出差，如「事假 09:00–12:00」，没有写「{Nothing}」。"),
        new BulkMakeupNote(Pending, "系统", Nothing,
            $"覆盖这天、还在审批中的请假、外出、出差、补卡单，没有写「{Nothing}」。审批中的单不参与核算；批下来并同步或导入后这天可能就不旷工了，有这一列的天先别急着豁免。"),
        new BulkMakeupNote(WorkNow, "系统", Nothing, "这天现在的工时。"),
        new BulkMakeupNote(WorkAfter, "系统", Nothing, "豁免旷工后这天的工时：被豁免的分钟加回工时，最多补到应出勤减去请假与没被豁免的迟到早退（外出、出差本来就算工时）。"),
        new BulkMakeupNote(Confirm, "HR", "否", $"核对没问题、要豁免这天的旷工就填「{Yes}」，可从下拉里选；留空 = 不豁免。只能填「{Yes}」或留空。"),
        new BulkMakeupNote(Remark, "HR", $"填了「{Yes}」就必填",
            $"写豁免的原因，至少 {AttendanceConsts.MinCorrectionReasonLength} 个字，作为豁免判定纠正的原因。"),
        new BulkMakeupNote("导入后", "", "",
            "每个填了「是」的天生成一条「豁免判定」纠正（豁免旷工，缺卡随之不判），原因取备注，可在纠正里逐条撤销，与手工豁免一样。导入完成后系统按人重算这些天。"),
        new BulkMakeupNote("有错时", "", "",
            $"导入前先预览，逐行列出问题：账号认不出或同一人同一天有两行、日期不在所选周期内、确认豁免不是「{Yes}」或空、填了「{Yes}」但备注不足 {AttendanceConsts.MinCorrectionReasonLength} 个字。"
            + "有任何一处错误整份不导入，改好后重新上传。系统列改了不报错，导入也不读。"),
        new BulkMakeupNote("导出后情况变了", "", "",
            "导出之后这天已不旷工（补了卡、补了假），或已经被确认、豁免：这一天跳过，在预览里列出原因，不算错误，不用改文件。")
    };

    /// <summary>按表头认列，列序可以挪；缺了导入要读的列就整份读不了。全空的行跳过。</summary>
    public static List<BulkExcuseRow> Parse(IReadOnlyList<IReadOnlyList<object?>> grid)
    {
        if (grid.Count == 0) throw Invalid("没有表头");
        var header = grid[0].Select(v => BulkMakeupSheet.Text(v)).ToList();
        int Require(string name) => header.IndexOf(name) is var i and >= 0 ? i : throw Invalid($"找不到「{name}」列");
        var account = Require(Account);
        var date = Require(Date);
        var confirm = Require(Confirm);
        var remark = Require(Remark);

        var rows = new List<BulkExcuseRow>();
        for (var r = 1; r < grid.Count; r++)
        {
            var row = grid[r];
            if (row.All(v => BulkMakeupSheet.Text(v).Length == 0)) continue;
            object? At(int i) => i < row.Count ? row[i] : null;
            rows.Add(new BulkExcuseRow(r + 1, BulkMakeupSheet.Text(At(account)), At(date), At(confirm), BulkMakeupSheet.Text(At(remark))));
        }
        return rows;
    }

    /// <summary>
    /// 豁免表比核算异常的旷工少列的天，写在「填写说明」末尾：HR 拿两份表对数时知道差在哪。都为 0 时说明两边一致。
    /// </summary>
    public static BulkMakeupNote GapNote(int listedDays, int concludedDays, int todayDays, int noAccountPeople, int noAccountDays)
    {
        var parts = new List<string>();
        if (concludedDays > 0) parts.Add($"HR 已下过结论（确认无误、以文员为准等）{concludedDays} 天");
        if (todayDays > 0) parts.Add($"今天还没过完 {todayDays} 天");
        if (noAccountDays > 0) parts.Add($"没有企微账号 {noAccountPeople} 人 {noAccountDays} 天");
        var text = parts.Count == 0
            ? $"本表列 {listedDays} 天，与核算异常里同一范围的旷工天数一致。"
            : $"本表列 {listedDays} 天。核算异常里同一范围的旷工另有 {string.Join("、", parts)}，不在本表。";
        return new BulkMakeupNote("与核算异常对数", "", "", text);
    }

    public static BusinessException Invalid(string reason) => new BusinessException(AttendanceErrorCodes.BulkExcuseSheetInvalid).WithData("Reason", reason);
}
