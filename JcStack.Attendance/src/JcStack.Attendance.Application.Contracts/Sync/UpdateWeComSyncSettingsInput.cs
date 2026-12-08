using System;
using System.Collections.Generic;
using System.Globalization;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Auditing;

namespace JcStack.Attendance.Sync;

[Serializable]
public class UpdateWeComSyncSettingsInput : IValidatableObject
{
    public string? CorpId { get; set; }

    /// <summary>为空表示不修改已保存的密钥，界面上因此不必回显它。</summary>
    [DisableAuditing]
    public string? AppSecret { get; set; }

    public DateOnly? SyncFrom { get; set; }

    /// <summary>为 null 表示不修改已保存的映射，不带这一项的旧调用因此不会把它清空。</summary>
    public WeComApprovalFieldsDto? ApprovalFields { get; set; }

    /// <summary>为 null 表示不修改；0 为只同步当月。</summary>
    [Range(0, AttendanceConsts.MaxWeComApprovalMonthsAround)]
    public int? ApprovalMonthsAround { get; set; }

    /// <summary>为 null 表示不修改；空列表即关掉自动同步。每项 HH:mm（24 小时制）。</summary>
    public List<string>? AutoSyncTimes { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (AutoSyncTimes is null) yield break;
        if (AutoSyncTimes.Count > AttendanceConsts.MaxWeComAutoSyncTimes)
            yield return new ValidationResult($"自动同步时间点最多 {AttendanceConsts.MaxWeComAutoSyncTimes} 个", new[] { nameof(AutoSyncTimes) });
        foreach (var time in AutoSyncTimes)
            if (!TimeOnly.TryParseExact(time?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                yield return new ValidationResult($"自动同步时间点要写成 HH:mm：{time}", new[] { nameof(AutoSyncTimes) });
    }
}
