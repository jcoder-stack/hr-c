using System;

namespace JcStack.Attendance.Policy;

/// <summary>下一年默认日历是否就绪，以及没就绪时卡在哪一步。</summary>
[Serializable]
public class NextYearCalendarStatusDto
{
    /// <summary>与自动拉取作业同一套窗口算法的目标年；窗口外为明年。</summary>
    public int Year { get; set; }
    /// <summary>今天是否落在自动拉取窗口内；窗口外不需要提醒。</summary>
    public bool InWindow { get; set; }
    /// <summary>目标年已经开始（窗口跨过元旦的那一段）：仍未就绪的话排班与核算已经在用一本空日历。</summary>
    public bool YearStarted { get; set; }
    /// <summary>目标年有启用中的默认日历且至少一条条目。</summary>
    public bool CalendarReady { get; set; }
    public StatutoryArrangementState ArrangementState { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    /// <summary>最近一次取数失败的原因，成功后清空。</summary>
    public string? LastError { get; set; }
    public CalendarNotFilledReason NotFilledReason { get; set; }
}
