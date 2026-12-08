using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Serializable]
public class ShiftDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public ShiftType Type { get; set; }
    public int LateToleranceMinutes { get; set; }
    public int EarlyLeaveToleranceMinutes { get; set; }
    public int? RequiredPunchCount { get; set; }
    public TimeSpan? FlexInStart { get; set; }
    public TimeSpan? FlexInEnd { get; set; }
    public int? WorkDurationMinutes { get; set; }
    public TimeSpan? LunchStart { get; set; }
    public TimeSpan? LunchEnd { get; set; }
    /// <summary>班内休息段，按开始时刻升序；为空表示没有。</summary>
    public List<ShiftRestBreakDto> RestBreaks { get; set; } = new();
    public TimeSpan? OvertimeStartTime { get; set; }
    public TimeSpan? PunchWindowStart { get; set; }
    public TimeSpan? PunchWindowEnd { get; set; }
    public List<CheckInSegmentDto> Segments { get; set; } = new();
    /// <summary>分类色在色板里的序号（1..8），不分版本。</summary>
    public int ColorIndex { get; set; }
    /// <summary>有生效中的考勤组今天或今后的版本引用它（模式或按打卡匹配的候选班次）。只在列表与详情里填。</summary>
    public bool InUse { get; set; }

    /// <summary>这份规则所属版本的生效日；为空表示从一开始就用这一版。</summary>
    public DateOnly? RulesEffectiveFrom { get; set; }
    /// <summary>全部版本，按生效日升序；最后一项是最新一版。</summary>
    public List<PolicyVersionDto> Versions { get; set; } = new();

    /// <summary>本次保存后没能排上重算的周期；为空表示没有要重算的，或全部排上了。</summary>
    public List<SkippedPeriodDto> RecalculationSkipped { get; set; } = new();
}
