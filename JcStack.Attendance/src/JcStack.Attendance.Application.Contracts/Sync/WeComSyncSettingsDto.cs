using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Sync;

[Serializable]
public class WeComSyncSettingsDto
{
    public string? CorpId { get; set; }

    /// <summary>只告知是否已配置，应用密钥本身不外发。</summary>
    public bool AppSecretConfigured { get; set; }

    /// <summary>从哪一天开始用接口同步。</summary>
    public DateOnly? SyncFrom { get; set; }

    /// <summary>审批单控件映射；未配置时各项为空列表。</summary>
    public WeComApprovalFieldsDto ApprovalFields { get; set; } = new();

    /// <summary>周期全量同步的假勤范围：周期前后各几个月，0 为只同步当月。</summary>
    public int ApprovalMonthsAround { get; set; }

    /// <summary>每天自动同步的时间点（HH:mm，租户时区，升序）；空列表即不自动同步。</summary>
    public List<string> AutoSyncTimes { get; set; } = new();
}
