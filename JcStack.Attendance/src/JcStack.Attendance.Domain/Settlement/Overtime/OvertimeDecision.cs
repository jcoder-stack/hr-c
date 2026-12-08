using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

/// <summary>HR 对一个人一天加班的核对决定：以系统为准、以申请为准、以文员表为准，或手填一个数。没有这条记录即还没核对。</summary>
public class OvertimeDecision : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual OvertimeDecisionBasis Basis { get; private set; }
    /// <summary>定下的加班分钟：手填的数，或以文员为准时当时文员折出的数；其他依据为空。</summary>
    public virtual int? ManualMinutes { get; private set; }

    protected OvertimeDecision() { }

    public OvertimeDecision(Guid id, Guid? tenantId, Guid employeeId, DateOnly date, OvertimeDecisionBasis basis, int? manualMinutes) : base(id)
    {
        TenantId = tenantId;
        EmployeeId = employeeId;
        Date = date;
        Decide(basis, manualMinutes);
    }

    public virtual void Decide(OvertimeDecisionBasis basis, int? manualMinutes)
    {
        var carriesMinutes = CarriesMinutes(basis);
        if (carriesMinutes && manualMinutes is not (>= 0 and <= 24 * 60))
            throw new BusinessException(AttendanceErrorCodes.OvertimeManualMinutesInvalid);
        Basis = basis;
        ManualMinutes = carriesMinutes ? manualMinutes : null;
    }

    /// <summary>这个依据定下的是一个具体的数（手填、文员），而不是随系统或申请走。</summary>
    public static bool CarriesMinutes(OvertimeDecisionBasis basis) => basis is OvertimeDecisionBasis.Manual or OvertimeDecisionBasis.Clerk;
}
