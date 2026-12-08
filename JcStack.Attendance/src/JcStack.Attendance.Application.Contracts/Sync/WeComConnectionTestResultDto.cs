using System;

namespace JcStack.Attendance.Sync;

[Serializable]
public class WeComConnectionTestResultDto
{
    public bool Success { get; set; }

    /// <summary>企微通讯录人数，连通时才有。</summary>
    public int? MemberCount { get; set; }

    /// <summary>连不通的原因，已本地化，不含密钥。</summary>
    public string? Error { get; set; }
}
