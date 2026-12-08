using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Sync;

[Serializable]
public class WeComEmployeeSyncResultDto
{
    public Guid RunId { get; set; }
    public int PunchesCreated { get; set; }
    public int ApprovalsCreated { get; set; }
    public int ApprovalsUpdated { get; set; }
    public int ApprovalsRevoked { get; set; }

    /// <summary>重算已发起；没发起时数据已入库，需手动重算，原因见 <see cref="Notices"/>。</summary>
    public bool RecalculationStarted { get; set; }

    /// <summary>需要告知 HR 的提示，如重算没能发起的原因。</summary>
    public List<string> Notices { get; set; } = [];
}
