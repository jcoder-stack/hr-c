using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Schedule;

/// <summary>一条把人群指向考勤组的规则。人群由部门或标签给出，二者恰有一个。
/// 标签目标没有「含子部门」——那是标签自己的部门成员行上的事，不是规则的事。</summary>
public class AssignmentRule : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid AttendanceGroupId { get; private set; }
    public virtual Guid? DepartmentId { get; private set; }
    public virtual Guid? TagId { get; private set; }

    /// <summary>同类规则（部门对部门、标签对标签）之间的次序，高的赢，同档才算冲突或需要额外裁定。
    /// 0 表示「没人排过次序」——全部相等时系统拒绝择一，次序只有业务方自己指定了才存在。</summary>
    public virtual int Priority { get; private set; }

    public virtual bool IncludeSubDepartments { get; private set; }
    public virtual DateOnly EffectiveDate { get; private set; }
    public virtual DateOnly? ExpiryDate { get; private set; }
    public virtual List<Guid> ExcludedEmployeeIds { get; private set; } = new();

    public bool IsTagTarget => TagId.HasValue;

    protected AssignmentRule() { }

    private AssignmentRule(Guid id, Guid? tenantId, Guid attendanceGroupId, DateOnly effectiveDate, DateOnly? expiryDate) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        AttendanceGroupId = attendanceGroupId;
        SetPeriod(effectiveDate, expiryDate);
    }

    public static AssignmentRule ForDepartment(Guid id, Guid? tenantId, Guid attendanceGroupId, Guid departmentId, bool includeSubDepartments, DateOnly effectiveDate, DateOnly? expiryDate, int priority)
        => new AssignmentRule(id, tenantId, attendanceGroupId, effectiveDate, expiryDate).SetDepartmentTarget(attendanceGroupId, departmentId, includeSubDepartments, priority);

    public static AssignmentRule ForTag(Guid id, Guid? tenantId, Guid attendanceGroupId, Guid tagId, DateOnly effectiveDate, DateOnly? expiryDate, int priority)
        => new AssignmentRule(id, tenantId, attendanceGroupId, effectiveDate, expiryDate).SetTagTarget(attendanceGroupId, tagId, priority);

    public virtual AssignmentRule SetPeriod(DateOnly effectiveDate, DateOnly? expiryDate)
    {
        if (expiryDate.HasValue && expiryDate < effectiveDate)
            throw new BusinessException(AttendanceErrorCodes.AssignmentPeriodInvalid).WithData("EffectiveDate", effectiveDate).WithData("ExpiryDate", expiryDate);
        EffectiveDate = effectiveDate;
        ExpiryDate = expiryDate;
        return this;
    }

    /// <summary>在 <paramref name="date"/> 当天或之后仍会驱动排班。生效日在将来的规则也算——它迟早会开始管人。</summary>
    public virtual bool IsInEffectOnOrAfter(DateOnly date) => ExpiryDate == null || ExpiryDate >= date;

    public virtual AssignmentRule SetDepartmentTarget(Guid attendanceGroupId, Guid departmentId, bool includeSubDepartments, int priority)
    {
        AttendanceGroupId = attendanceGroupId;
        DepartmentId = departmentId;
        TagId = null;
        Priority = priority;
        IncludeSubDepartments = includeSubDepartments;
        return this;
    }

    public virtual AssignmentRule SetTagTarget(Guid attendanceGroupId, Guid tagId, int priority)
    {
        AttendanceGroupId = attendanceGroupId;
        TagId = tagId;
        DepartmentId = null;
        IncludeSubDepartments = false;
        Priority = priority;
        return this;
    }

    /// <summary>把本规则排到 <paramref name="other"/> 之上。由领域算出新数字，不让调用方自己编，
    /// 否则「比它高」这件事在不同入口下会得到不同的值。两条规则必须同为部门规则或同为标签规则——
    /// 部门规则与标签规则的裁定另有次序（手工 > 标签 > 部门），不是同一把尺子。</summary>
    public virtual AssignmentRule PrioritiseAbove(AssignmentRule other)
    {
        if (IsTagTarget != other.IsTagTarget)
            throw new BusinessException(AttendanceErrorCodes.AssignmentRuleTargetInvalid);
        if (Priority <= other.Priority) Priority = other.Priority + 1;
        return this;
    }

    public virtual AssignmentRule SetExcluded(IEnumerable<Guid> employeeIds)
    {
        ExcludedEmployeeIds = employeeIds.Distinct().ToList();
        return this;
    }
}
