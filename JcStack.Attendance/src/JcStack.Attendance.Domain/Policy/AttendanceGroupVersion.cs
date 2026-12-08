using System;
using Volo.Abp;

namespace JcStack.Attendance.Policy;

/// <summary>考勤组比当前版更早的一版规则；生效到下一版的生效日前一天。只能经由组的 ReplaceTimeline 增删。</summary>
public class AttendanceGroupVersion
{
    /// <summary>为空表示从一开始就用这一版，只有最早一版可以为空。</summary>
    public virtual DateOnly? EffectiveFrom { get; private set; }
    public virtual AttendanceGroupRules Rules { get; private set; } = null!;

    // 核算逐天取版本，视图按版本缓存，不随天新建
    private AttendanceGroup? _view;

    protected AttendanceGroupVersion() { }

    internal AttendanceGroupVersion(DateOnly? effectiveFrom, AttendanceGroupRules rules)
    {
        EffectiveFrom = effectiveFrom;
        Rules = Check.NotNull(rules, nameof(rules));
    }

    internal AttendanceGroup ViewOf(AttendanceGroup owner) => _view ??= AttendanceGroup.ReadOnlyView(owner, EffectiveFrom, Rules);

    internal void ForgetView() => _view = null;
}
