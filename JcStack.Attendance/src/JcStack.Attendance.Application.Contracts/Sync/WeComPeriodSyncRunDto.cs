using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Sync;

[Serializable]
public class WeComPeriodSyncRunDto
{
    public Guid RunId { get; set; }
    public SyncRunStatus Status { get; set; }
    /// <summary>手动点的还是到点自动跑的。</summary>
    public SyncTrigger Trigger { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string? FailureReason { get; set; }
    public int Members { get; set; }
    public int RosterActiveEmployees { get; set; }
    public int CoveredEmployees { get; set; }
    public int PunchesCreated { get; set; }
    public int ApprovalsCreated { get; set; }
    public int ApprovalsUpdated { get; set; }
    public int ApprovalsRevoked { get; set; }

    /// <summary>HR 要去处理的情形，按处理的先后排好；没有记录的类不返回。</summary>
    public List<WeComPeriodSyncGroupDto> ToHandle { get; set; } = new();

    /// <summary>仅供查看的明细，没有记录的类不返回。</summary>
    public List<WeComPeriodSyncGroupDto> Informational { get; set; } = new();
}

[Serializable]
public class WeComPeriodSyncGroupDto
{
    public SyncRunItemType Type { get; set; }
    public List<WeComPeriodSyncItemDto> Items { get; set; } = new();
}

[Serializable]
public class WeComPeriodSyncItemDto
{
    public Guid? EmployeeId { get; set; }
    public string? Account { get; set; }
    public string Message { get; set; } = string.Empty;
}
