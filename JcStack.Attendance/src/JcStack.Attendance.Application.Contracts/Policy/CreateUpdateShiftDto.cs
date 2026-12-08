using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Policy;

[Serializable]
public class CreateUpdateShiftDto : ExtensibleObject
{
    [Required, StringLength(AttendanceConsts.MaxCodeLength)]
    public string Code { get; set; } = null!;

    [Required, StringLength(AttendanceConsts.MaxNameLength)]
    public string Name { get; set; } = null!;

    public ShiftType Type { get; set; }

    /// <summary>分类色序号；新建时留空由系统挑用得最少的一种，更新时留空保持不变。只是显示属性，不分版本。</summary>
    [Range(1, AttendanceConsts.ShiftColorCount)]
    public int? ColorIndex { get; set; }

    [Range(0, 240)]
    public int LateToleranceMinutes { get; set; }

    [Range(0, 240)]
    public int EarlyLeaveToleranceMinutes { get; set; }

    public List<CheckInSegmentDto> Segments { get; set; } = new();

    public int? RequiredPunchCount { get; set; }
    public TimeSpan? FlexInStart { get; set; }
    public TimeSpan? FlexInEnd { get; set; }
    public int? WorkDurationMinutes { get; set; }
    public TimeSpan? LunchStart { get; set; }
    public TimeSpan? LunchEnd { get; set; }
    /// <summary>班内休息段：不打卡、不计工时，只有固定班能配。更新时整份替换，留空即没有班内休息。</summary>
    public List<ShiftRestBreakDto> RestBreaks { get; set; } = new();
    public TimeSpan? OvertimeStartTime { get; set; }

    /// <summary>最早 / 最晚可打卡时刻，相对当日 00:00，超过 24 小时表示次日；须成对给出，留空表示沿用租户容差。</summary>
    public TimeSpan? PunchWindowStart { get; set; }
    public TimeSpan? PunchWindowEnd { get; set; }

    /// <summary>规则从哪天起生效：等于已有某版的生效日就修正这一版（它覆盖的日子全部按新规则），否则从这天起新增一版。
    /// 为空指没有生效日的那一版：只有这一版时直接可用，已分版本时要同时把 <see cref="UndatedVersion"/> 设为 true；创建时忽略。</summary>
    public DateOnly? EffectiveFrom { get; set; }

    /// <summary>明说这次改的是没有生效日的那一版（最早一版）。已分版本后生效日为空也可能是漏传，所以要单独声明；给了生效日时不起作用。</summary>
    public bool UndatedVersion { get; set; }

    /// <summary>保存后是否立刻按影响面重算。默认 false：不点确认就不动任何已核算的结果。</summary>
    public bool RecalculateAfterSave { get; set; }
}
