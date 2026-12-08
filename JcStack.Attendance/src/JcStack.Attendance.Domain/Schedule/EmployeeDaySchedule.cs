using System;
using System.Collections.Generic;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Schedule;

public class EmployeeDaySchedule : Entity<Guid>, IMultiTenant, IHasConcurrencyStamp
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual DayKind Kind { get; private set; }
    public virtual Guid? AttendanceGroupId { get; private set; }
    public virtual Guid? ShiftId { get; private set; }
    public virtual DateTime WindowStartUtc { get; private set; }
    public virtual DateTime WindowEndUtc { get; private set; }
    public virtual AssignmentSource AssignmentSource { get; private set; }
    public virtual ScheduleDecidedBy DecidedBy { get; private set; }
    public virtual int Version { get; private set; }
    public virtual string ConcurrencyStamp { get; set; } = null!;

    protected EmployeeDaySchedule() { }

    public EmployeeDaySchedule(Guid id, Guid? tenantId, Guid employeeId, DateOnly date, ScheduleDecision decision) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        EmployeeId = employeeId;
        Date = date;
        Version = 1;
        Copy(decision);
    }

    /// <summary>与现值不同才覆盖并递增 Version；返回是否变化。</summary>
    public virtual bool Apply(ScheduleDecision d)
    {
        if (DiffAgainst(d) is null) return false;
        Copy(d);
        Version++;
        return true;
    }

    /// <summary>与决定有差异时返回 <c>"Changed=" + 变化字段名</c>，一致则返回 null。</summary>
    /// <remarks>与 <see cref="Apply"/> 同一套比对：重排要不要覆盖这一行就是按它判定的，
    /// 巡检报「已过期」必须与重排真会改的完全一致，否则会报出重排后并无变化的假问题。
    /// 字段名顺序固定，两个窗口时间合并成一个 Window，让同根因的多天折叠成一条。</remarks>
    public virtual string? DiffAgainst(ScheduleDecision d)
    {
        var changed = new List<string>();
        if (Kind != d.Kind) changed.Add(nameof(Kind));
        if (AttendanceGroupId != d.AttendanceGroupId) changed.Add(nameof(AttendanceGroupId));
        if (ShiftId != d.ShiftId) changed.Add(nameof(ShiftId));
        if (WindowStartUtc != d.WindowStartUtc || WindowEndUtc != d.WindowEndUtc) changed.Add("Window");
        if (AssignmentSource != d.AssignmentSource) changed.Add(nameof(AssignmentSource));
        if (DecidedBy != d.DecidedBy) changed.Add(nameof(DecidedBy));
        return changed.Count == 0 ? null : "Changed=" + string.Join(",", changed);
    }

    private void Copy(ScheduleDecision d)
    {
        Kind = d.Kind;
        AttendanceGroupId = d.AttendanceGroupId;
        ShiftId = d.ShiftId;
        WindowStartUtc = d.WindowStartUtc;
        WindowEndUtc = d.WindowEndUtc;
        AssignmentSource = d.AssignmentSource;
        DecidedBy = d.DecidedBy;
    }
}
