namespace JcStack.Attendance.Directory;

/// <summary>计薪方式；员工未标注时为 null，月报里留在月薪考勤统计。</summary>
public enum PayType
{
    Monthly = 0,
    GeneralHourly = 1,
    Hourly = 2,
    Piece = 3
}

public static class PayTypes
{
    /// <summary>一线三类：普工计时、计时、计件（由部门文员记考勤表的人）。</summary>
    public static bool IsFrontline(PayType? payType) => payType is PayType.GeneralHourly or PayType.Hourly or PayType.Piece;
}
