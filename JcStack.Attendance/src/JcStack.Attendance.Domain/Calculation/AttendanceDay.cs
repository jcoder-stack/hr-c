using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Calculation;

/// <summary>一人一天一条的核算结果快照；覆盖式写入，Segments/AppliedRequests/Warnings 每次重建。</summary>
public class AttendanceDay : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual int ScheduleVersion { get; private set; }
    public virtual DayKind Kind { get; private set; }
    public virtual Guid? AttendanceGroupId { get; private set; }
    public virtual Guid? ShiftId { get; private set; }
    public virtual DayFigures Figures { get; private set; } = DayFigures.Empty;
    /// <summary>套用豁免前的原算值。EF Core 10 的复杂类型不能为空，所以用 <see cref="HasRawFigures"/> 表达「没有豁免」。</summary>
    public virtual DayFigures RawFigures { get; private set; } = DayFigures.Empty;
    public virtual bool HasRawFigures { get; private set; }
    /// <summary>非空表示这天的结果套用了某条人工纠正的判定。</summary>
    public virtual Guid? CorrectionId { get; private set; }
    public virtual DateTime CalculatedAtUtc { get; private set; }
    public virtual Guid? RecalculationRunId { get; private set; }
    /// <summary>这一天按哪种核算方式算的。月汇总按它区分是否从实际出勤里扣请假，不回查组的当前配置，封账后改组不影响已定格的数字。</summary>
    public virtual SettlementMode SettlementMode { get; private set; }
    /// <summary>这天是否套用了入职当天豁免。</summary>
    public virtual bool HireDayExempt { get; private set; }
    /// <summary>这天是否套用了离职当天豁免。</summary>
    public virtual bool LeaveDayExempt { get; private set; }

    /// <summary>这天的补卡次数：企微已通过的补卡审批，加上勾了「记补卡次数」且未作废的补卡纠正。</summary>
    public virtual int MakeupCount { get; private set; }
    /// <summary>系统算出加班时的来历（时段、取整前分钟、取整规则），供逐日页解释；加班取自文员表或没统计时为空。</summary>
    public virtual OvertimeDetail? OvertimeDetail { get; private set; }

    private readonly List<SegmentResult> _segments = new();
    private readonly List<AppliedRequest> _appliedRequests = new();
    private readonly List<CalculationWarning> _warnings = new();
    public virtual IReadOnlyList<SegmentResult> Segments => _segments.AsReadOnly();
    public virtual IReadOnlyList<AppliedRequest> AppliedRequests => _appliedRequests.AsReadOnly();
    public virtual IReadOnlyList<CalculationWarning> Warnings => _warnings.AsReadOnly();

    protected AttendanceDay() { }

    public AttendanceDay(Guid id, Guid? tenantId, Guid employeeId, DateOnly date) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        EmployeeId = employeeId;
        Date = date;
    }

    /// <summary>覆盖全部字段并重建子集合；返回业务字段是否变化（CalculatedAtUtc/RecalculationRunId 每次都更新，不计入变化）。</summary>
    public virtual bool Apply(DayResult r, int scheduleVersion, DayKind kind, Guid? groupId, Guid? shiftId, Guid? correctionId, Guid? runId, DateTime nowUtc, int makeupCount = 0)
    {
        var newSegments = r.Segments.Select(s => new SegmentResult(s)).ToList();
        var newApplied = r.AppliedRequests.Select(a => new AppliedRequest(a)).ToList();
        var newWarnings = r.Warnings.Select(w => new CalculationWarning(w)).ToList();
        var hasRaw = r.RawFigures != null;

        var changed = SettlementMode != r.Mode || ScheduleVersion != scheduleVersion || Kind != kind || AttendanceGroupId != groupId || ShiftId != shiftId || CorrectionId != correctionId
            || Figures != r.Figures || HasRawFigures != hasRaw || RawFigures != (r.RawFigures ?? DayFigures.Empty) || HireDayExempt != r.HireDayExempt || LeaveDayExempt != r.LeaveDayExempt || MakeupCount != makeupCount || !Equals(OvertimeDetail, r.Overtime)
            || !_segments.SequenceEqual(newSegments) || !_appliedRequests.SequenceEqual(newApplied) || !_warnings.SequenceEqual(newWarnings);

        SettlementMode = r.Mode;
        HireDayExempt = r.HireDayExempt;
        LeaveDayExempt = r.LeaveDayExempt;
        MakeupCount = makeupCount;
        OvertimeDetail = r.Overtime;
        ScheduleVersion = scheduleVersion; Kind = kind; AttendanceGroupId = groupId; ShiftId = shiftId; CorrectionId = correctionId;
        Figures = r.Figures;
        HasRawFigures = hasRaw; RawFigures = r.RawFigures ?? DayFigures.Empty;
        if (changed)
        {
            _segments.Clear(); _segments.AddRange(newSegments);
            _appliedRequests.Clear(); _appliedRequests.AddRange(newApplied);
            _warnings.Clear(); _warnings.AddRange(newWarnings);
        }
        CalculatedAtUtc = nowUtc; RecalculationRunId = runId;
        return changed;
    }
}
