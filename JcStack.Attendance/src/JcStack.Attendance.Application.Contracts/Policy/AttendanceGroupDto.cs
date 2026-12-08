using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Serializable]
public class AttendanceGroupDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public bool IsActive { get; set; }
    public WorkPatternDto WorkPattern { get; set; } = null!;
    public string? HolidayCalendarCode { get; set; }
    public int? MonthlyOvertimeCapMinutes { get; set; }
    public bool OvertimeEnabled { get; set; }
    public int? MakeupDeadlineHours { get; set; }
    /// <summary>是否判罚：false 时该组不生成异常、不计旷工分钟。</summary>
    public bool GenerateIssues { get; set; }
    /// <summary>核算方式；Manual 的组只排班不核算，月报该人一行标人工核算。</summary>
    public SettlementMode SettlementMode { get; set; }
    public int? LateAbsenceGraceMinutes { get; set; }
    public int? LateAbsenceStepMinutes { get; set; }
    public int? EarlyLeaveAbsenceGraceMinutes { get; set; }
    public int? EarlyLeaveAbsenceStepMinutes { get; set; }
    public List<OvertimeRuleDto> OvertimeRules { get; set; } = new();
    public ShiftMatchDto? ShiftMatch { get; set; }

    /// <summary>这份规则所属版本的生效日；为空表示从一开始就用这一版。</summary>
    public DateOnly? RulesEffectiveFrom { get; set; }
    /// <summary>全部版本，按生效日升序；最后一项是最新一版。</summary>
    public List<PolicyVersionDto> Versions { get; set; } = new();

    /// <summary>本次保存后没能排上重算的周期；为空表示没有要重算的，或全部排上了。</summary>
    public List<SkippedPeriodDto> RecalculationSkipped { get; set; } = new();
}
