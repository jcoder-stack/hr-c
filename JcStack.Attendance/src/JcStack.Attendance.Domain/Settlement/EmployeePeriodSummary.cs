using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

/// <summary>一人一周期一条的汇总快照；覆盖式写入，数字与 <see cref="SummaryResult"/> 共用同一个 <see cref="SummaryFigures"/>。</summary>
public class EmployeePeriodSummary : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid PeriodId { get; private set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual SummaryFigures Figures { get; private set; } = SummaryFigures.Empty;
    /// <summary>该人该周期的核算方式。Manual 时 Apply 覆盖的字段一律为零，数字由 HR 人工填；PresumedPresent 时数字照填，只是工作日不看打卡。</summary>
    public virtual SettlementMode SettlementMode { get; private set; }
    /// <summary>汇总时的部门名快照。</summary>
    public virtual string? DepartmentName { get; private set; }
    /// <summary>汇总时的考勤组名快照，周期内换过组时取覆盖天数最多的那个组。</summary>
    public virtual string? AttendanceGroupName { get; private set; }

    /// <summary>汇总时的计薪方式快照；未标注为 null。</summary>
    public virtual PayType? PayType { get; private set; }
    /// <summary>汇总时的用工主体快照。</summary>
    public virtual string? LaborEntity { get; private set; }

    private readonly List<SummaryLeaveByType> _leaveByType = new();
    public virtual IReadOnlyList<SummaryLeaveByType> LeaveByType => _leaveByType.AsReadOnly();

    protected EmployeePeriodSummary() { }

    public EmployeePeriodSummary(Guid id, Guid? tenantId, Guid periodId, Guid employeeId) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        PeriodId = periodId;
        EmployeeId = employeeId;
    }

    /// <summary>覆盖全部字段并重建按假别明细；返回业务字段是否变化。</summary>
    public virtual bool Apply(SummaryResult r)
    {
        var newTypes = r.LeaveByType.Select(x => new SummaryLeaveByType(x)).OrderBy(x => x.LeaveType).ToList();
        // 从库里加载的明细没有固定顺序，按假别排好再比，否则同样的明细会被当成变化重写
        var changed = Figures != r.Figures || !_leaveByType.OrderBy(x => x.LeaveType).SequenceEqual(newTypes);
        Figures = r.Figures;
        if (changed) { _leaveByType.Clear(); _leaveByType.AddRange(newTypes); }
        return changed;
    }

    /// <summary>记下汇总当时的部门与考勤组；返回是否变化，与 Apply 同一约定。</summary>
    /// <remarks>
    /// 冗余进汇总行有两个理由：服务端分页排序要求这两个值在被排序的表上；更重要的是汇总行本身就是快照，
    /// 现查只会给出「今天的部门」，而翻一个已封账的月份要看的是那个月的部门与组。
    /// </remarks>
    public virtual bool SetOwner(string? departmentName, string? attendanceGroupName)
    {
        departmentName = Check.Length(departmentName, nameof(departmentName), AttendanceConsts.MaxDepartmentPathsLength);
        attendanceGroupName = Check.Length(attendanceGroupName, nameof(attendanceGroupName), AttendanceConsts.MaxNameLength);
        if (DepartmentName == departmentName && AttendanceGroupName == attendanceGroupName) return false;
        DepartmentName = departmentName;
        AttendanceGroupName = attendanceGroupName;
        return true;
    }

    /// <summary>记下汇总当时的计薪方式与用工主体；返回是否变化，与 SetOwner 同一约定。</summary>
    public virtual bool SetPayProfile(PayType? payType, string? laborEntity)
    {
        laborEntity = Check.Length(laborEntity, nameof(laborEntity), AttendanceConsts.MaxNameLength);
        if (PayType == payType && LaborEntity == laborEntity) return false;
        PayType = payType;
        LaborEntity = laborEntity;
        return true;
    }

    /// <summary>返回是否变化，与 Apply 同一约定，调用方用 | 合并两个结果决定要不要写库。</summary>
    public virtual bool SetSettlementMode(SettlementMode mode)
    {
        if (SettlementMode == mode) return false;
        SettlementMode = mode;
        return true;
    }
}
