namespace JcStack.Attendance.Calculation;

/// <summary>被折算与零碎的假勤列表的类别筛选；不传为全部。</summary>
public enum AdjustedRequestCategory
{
    /// <summary>采用时长与原始时长不同。</summary>
    Adjusted = 0,
    /// <summary>请假的开始或结束时刻零碎。</summary>
    Fragmented = 1
}
