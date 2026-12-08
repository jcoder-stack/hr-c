using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Correction;

[Serializable]
public class RevokeConfirmDayDto
{
    public DateOnly Date { get; set; }
    public Guid CorrectionId { get; set; }
    /// <summary>确认当时记下的判定人话，如「迟到 12 分钟、缺下班卡」。</summary>
    public string Verdict { get; set; } = null!;
    /// <summary>确认人的显示名；确认人账号已删除或查不到时为空，由调用方写「确认人不详」。</summary>
    public string? ConfirmedByName { get; set; }
    public DateTime ConfirmedAtUtc { get; set; }
}

[Serializable]
public class RevokeConfirmSkippedDayDto
{
    public DateOnly Date { get; set; }
    public RevokeConfirmSkipReason Reason { get; set; }
}

[Serializable]
public class RevokeConfirmPreviewDto
{
    public List<RevokeConfirmDayDto> Revocable { get; set; } = new();
    /// <summary>只在指定了日期时才有：被点名但不能撤销的日子与原因。</summary>
    public List<RevokeConfirmSkippedDayDto> Skipped { get; set; } = new();
}

[Serializable]
public class RevokeConfirmResultDto
{
    public int RevokedCount { get; set; }
    public List<DateOnly> Dates { get; set; } = new();
}
