using System;

namespace JcStack.Attendance.Sync;

[Serializable]
public class WeComSyncStatusDto
{
    /// <summary>企业 ID、应用密钥与同步起始日期是否填全。</summary>
    public bool Configured { get; set; }

    /// <summary>最近一次成功（含部分成功）同步的完成时刻。</summary>
    public DateTime? LastSucceededAtUtc { get; set; }

    /// <summary>打卡已同步到的时刻（水位）。</summary>
    public DateTime? SyncedUntilUtc { get; set; }

    /// <summary>此刻是否有企微同步在跑。</summary>
    public bool Running { get; set; }
}
