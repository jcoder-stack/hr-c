using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Policy;

[Serializable]
public class CreateUpdateAttendanceGroupDto : ExtensibleObject
{
    [Required, StringLength(AttendanceConsts.MaxCodeLength)]
    public string Code { get; set; } = null!;

    [Required, StringLength(AttendanceConsts.MaxNameLength)]
    public string Name { get; set; } = null!;

    [Required]
    public WorkPatternDto WorkPattern { get; set; } = null!;

    [StringLength(AttendanceConsts.MaxCodeLength)]
    public string? HolidayCalendarCode { get; set; }

    public int? MonthlyOvertimeCapMinutes { get; set; }

    /// <summary>是否统计加班时长；开启要求三类加班规则齐全且排班用到的班次都配了加班起算时刻。</summary>
    public bool OvertimeEnabled { get; set; }

    [Range(0, 2160)]
    public int? MakeupDeadlineHours { get; set; }

    /// <summary>是否判罚：false 时该组不生成异常、不计旷工分钟（高管组等免判罚）。</summary>
    public bool GenerateIssues { get; set; } = true;

    /// <summary>核算方式；创建时不传即 System，更新时不传则保留原值。</summary>
    [EnumDataType(typeof(SettlementMode))]
    public SettlementMode? SettlementMode { get; set; }

    public int? LateAbsenceGraceMinutes { get; set; }
    public int? LateAbsenceStepMinutes { get; set; }
    public int? EarlyLeaveAbsenceGraceMinutes { get; set; }
    public int? EarlyLeaveAbsenceStepMinutes { get; set; }

    /// <summary>为空表示该组不参与加班判定；一旦配置仍要求三类（工作日/休息日/法定假日）各一条，由领域层校验。</summary>
    public List<OvertimeRuleDto> OvertimeRules { get; set; } = new();

    /// <summary>按首次上班打卡匹配班次；为空表示不匹配，排班只按模式。</summary>
    public ShiftMatchDto? ShiftMatch { get; set; }

    /// <summary>规则从哪天起生效：等于已有某版的生效日就修正这一版（它覆盖的日子全部按新规则），否则从这天起新增一版。
    /// 为空指没有生效日的那一版：只有这一版时直接可用，已分版本时要同时把 <see cref="UndatedVersion"/> 设为 true；创建时忽略。</summary>
    public DateOnly? EffectiveFrom { get; set; }

    /// <summary>明说这次改的是没有生效日的那一版（最早一版）。已分版本后生效日为空也可能是漏传，所以要单独声明；给了生效日时不起作用。</summary>
    public bool UndatedVersion { get; set; }

    /// <summary>保存后是否立刻按影响面重算。默认 false：不点确认就不动任何已核算的结果。</summary>
    public bool RecalculateAfterSave { get; set; }
}
