using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Policy;

/// <summary>按申请类型（请假按假别）的有效时长口径：起步、步长、取整方向、是否扣午休；天数口径决定落在休息日的假是否计入。</summary>
public class RequestPolicy : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual RequestKind Kind { get; private set; }
    public virtual LeaveType? LeaveType { get; private set; }
    public virtual LeaveDurationBasis DurationBasis { get; private set; }
    public virtual int MinimumMinutes { get; private set; }
    public virtual int RoundingMinutes { get; private set; }
    public virtual RoundingMode RoundingMode { get; private set; }
    public virtual bool DeductLunch { get; private set; }
    /// <summary>计量单位，对应企微假别的「请假单位」：按天时用到哪个半天就按那个半天的实际班内时长计，不满半天按半天，起步与取整不再生效。只有请假可按天。</summary>
    public virtual DurationUnit Unit { get; private set; }
    /// <summary>按天计量时的起步，以半天为单位：0 不起步、1 为 0.5 天、2 为 1 天。按小时时为 0。</summary>
    public virtual int MinimumHalfDays { get; private set; }
    /// <summary>落在一天内的请假，单据在上班前、下班后的部分照单据时刻计入，不按上下班截掉；午休与段间休息照扣。只有请假可开，默认关。</summary>
    public virtual bool CountOutsideShift { get; private set; }

    protected RequestPolicy() { }

    public RequestPolicy(Guid id, Guid? tenantId, RequestKind kind, LeaveType? leaveType, LeaveDurationBasis basis, int minimumMinutes, int roundingMinutes, RoundingMode mode, bool deductLunch,
        DurationUnit unit = DurationUnit.Hours, int minimumHalfDays = 0, bool countOutsideShift = false) : base(id)
    {
        // 请假的口径按假别分，外出与出差没有假别可分
        if (kind == RequestKind.Leave ? leaveType == null : leaveType != null)
            throw new BusinessException(AttendanceErrorCodes.RequestPolicyInvalid).WithData("Reason", "LeaveType");
        TenantId = tenantId ?? TenantId;
        Kind = kind;
        LeaveType = leaveType;
        SetRules(basis, minimumMinutes, roundingMinutes, mode, deductLunch, unit, minimumHalfDays, countOutsideShift);
    }

    /// <summary>取整分钟为 0 表示不取整（<see cref="DurationPolicy"/> 内部按步长 1 处理），业务方未配置就不折算。
    /// 按天计量时分钟起步与取整不生效，存成 0，免得留着的旧值被当成还在管用；按天起步只在按天时有。</summary>
    public virtual RequestPolicy SetRules(LeaveDurationBasis basis, int minimumMinutes, int roundingMinutes, RoundingMode mode, bool deductLunch,
        DurationUnit unit = DurationUnit.Hours, int minimumHalfDays = 0, bool countOutsideShift = false)
    {
        if (minimumHalfDays is < 0 or > 2 || (unit != DurationUnit.Days && minimumHalfDays != 0))
            throw new BusinessException(AttendanceErrorCodes.RequestPolicyInvalid).WithData("Reason", "MinimumHalfDays");
        // 按天计量用到的半天整段计，没有「截在上下班」这回事，班外照单据计入对它不生效
        if (unit == DurationUnit.Days) (minimumMinutes, roundingMinutes, countOutsideShift) = (0, 0, false);
        // 外出、出差没有企微假别的请假单位
        if (Kind != RequestKind.Leave && (unit != DurationUnit.Hours || countOutsideShift))
            throw new BusinessException(AttendanceErrorCodes.RequestPolicyInvalid).WithData("Reason", "LeaveOnly");
        if (minimumMinutes is < 0 or > 1440) throw new BusinessException(AttendanceErrorCodes.RequestPolicyInvalid).WithData("Reason", "MinimumMinutes");
        if (roundingMinutes is < 0 or > 1440) throw new BusinessException(AttendanceErrorCodes.RequestPolicyInvalid).WithData("Reason", "RoundingMinutes");
        DurationBasis = basis; MinimumMinutes = minimumMinutes; RoundingMinutes = roundingMinutes; RoundingMode = mode; DeductLunch = deductLunch;
        Unit = unit; MinimumHalfDays = minimumHalfDays; CountOutsideShift = countOutsideShift;
        return this;
    }

    public virtual DurationPolicy ToDurationPolicy() => new(MinimumMinutes, RoundingMinutes, RoundingMode, DeductLunch, Unit == DurationUnit.Days, MinimumHalfDays, CountOutsideShift);
}
