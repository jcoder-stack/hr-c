namespace JcStack.Attendance.Policy;

/// <summary>完整的国家放假安排已经在缓存里、却不会被自动填进默认日历的原因。</summary>
public enum CalendarNotFilledReason
{
    None = 0,
    /// <summary>租户关掉了自动填充开关。</summary>
    AutoFillOff = 1,
    /// <summary>那一年已有编码为 DEFAULT 的日历，但它停用了或不是默认：HR 动过这一年，系统不另建。</summary>
    DefaultCodeTaken = 2,
    /// <summary>租户的节假日法域与缓存里这份安排不同。</summary>
    OtherRegion = 3
}
