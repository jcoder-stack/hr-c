using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Import;

public enum PayMarkState { Marked, Unmarked, Ambiguous }

/// <summary>花名册上月薪 / 普工计时 / 计时 / 计件四列的标记结果：恰好标一列才算确定。</summary>
public sealed record HrRosterPayMark(PayMarkState State, PayType? Value)
{
    /// <summary>入参是已归一的单元格文本，非空即视为打了标记。</summary>
    public static HrRosterPayMark Resolve(string? monthly, string? generalHourly, string? hourly, string? piece)
    {
        var marked = new[] { (monthly, PayType.Monthly), (generalHourly, PayType.GeneralHourly), (hourly, PayType.Hourly), (piece, PayType.Piece) }
            .Where(x => !string.IsNullOrWhiteSpace(x.Item1)).Select(x => x.Item2).ToList();
        return marked.Count switch
        {
            0 => new HrRosterPayMark(PayMarkState.Unmarked, null),
            1 => new HrRosterPayMark(PayMarkState.Marked, marked[0]),
            _ => new HrRosterPayMark(PayMarkState.Ambiguous, null)
        };
    }
}
