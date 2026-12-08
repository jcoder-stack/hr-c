using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Directory;

[Serializable]
public class UnboundAccountDto
{
    public string Account { get; set; } = null!;
    public List<string> SeenNames { get; set; } = new();
    public DateOnly FirstSeen { get; set; }
    public DateOnly LastSeen { get; set; }
    public UnboundAccountReason Reason { get; set; }
    public UnboundAccountStatus Status { get; set; }
    public int PendingRowCount { get; set; }
    public Guid? BoundEmployeeId { get; set; }
    public string? BoundEmployeeName { get; set; }
    /// <summary>这个账号暂存行所在的批次，按批次新旧倒序。</summary>
    public List<UnboundAccountBatchDto> Batches { get; set; } = new();
}
