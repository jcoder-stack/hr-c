using System.Collections.Generic;
using Volo.Abp;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Policy;

public class OvertimeRule : ValueObject
{
    public DayKindCategory Category { get; private set; }
    public OvertimeCompensation Compensation { get; private set; }
    public decimal Multiplier { get; private set; }
    public int RoundingMinutes { get; private set; }
    /// <summary>取整单位大于 0 时必填；单位为 0（不取整）时不起作用，可为空。</summary>
    public RoundingMode? RoundingMode { get; private set; }
    public int? DailyCapMinutes { get; private set; }
    /// <summary>加班起步：当天加班不足这么多分钟记 0，达到的按取整规则照常计；空 = 不设起步。</summary>
    public int? MinimumMinutes { get; private set; }
    /// <summary>取整容忍：向下取整时，离下一档差的分钟不超过它就进一档（单位 60、容忍 5：55 分算 1 小时，1 小时 55 分算 2 小时）；空 = 不容忍。只配合向下取整，须小于取整单位。</summary>
    public int? RoundingToleranceMinutes { get; private set; }
    protected OvertimeRule() { }
    public OvertimeRule(DayKindCategory category, OvertimeCompensation compensation, decimal multiplier, int roundingMinutes, RoundingMode? roundingMode, int? dailyCapMinutes, int? minimumMinutes = null, int? roundingToleranceMinutes = null)
    {
        if (multiplier <= 0 || roundingMinutes < 0 || roundingMinutes > 240 || (roundingMinutes > 0 && roundingMode == null) || (dailyCapMinutes.HasValue && dailyCapMinutes <= 0)
            || minimumMinutes is <= 0 or > 1440
            || (roundingToleranceMinutes.HasValue && (roundingMode != Policy.RoundingMode.Down || roundingToleranceMinutes <= 0 || roundingToleranceMinutes >= roundingMinutes)))
            throw new BusinessException(AttendanceErrorCodes.OvertimeRulesIncomplete).WithData("Category", category);
        Category = category; Compensation = compensation; Multiplier = multiplier; RoundingMinutes = roundingMinutes; RoundingMode = roundingMode; DailyCapMinutes = dailyCapMinutes; MinimumMinutes = minimumMinutes; RoundingToleranceMinutes = roundingToleranceMinutes;
    }
    protected override IEnumerable<object> GetAtomicValues() { yield return Category; yield return Compensation; yield return Multiplier; yield return RoundingMinutes; yield return RoundingMode ?? (object)"none"; yield return DailyCapMinutes ?? 0; yield return MinimumMinutes ?? 0; yield return RoundingToleranceMinutes ?? 0; }
}
