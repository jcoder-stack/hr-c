using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Schedule;

/// <summary>一次批量分配会碰到的东西。<paramref name="OverrideRule"/> 里的分配不被改动，只是会被新的手工分配压住。</summary>
public sealed record BatchAssignmentPlan(
    Guid AttendanceGroupId,
    DateOnly EffectiveDate,
    DateOnly? ExpiryDate,
    IReadOnlyList<Guid> Create,
    IReadOnlyList<PlannedTruncation> TruncateManual,
    IReadOnlyList<EmployeeAssignment> DeleteManual,
    IReadOnlyList<PlannedPostponement> PostponeManual,
    IReadOnlyList<PlannedSplit> SplitManual,
    IReadOnlyList<EmployeeAssignment> OverrideRule,
    IReadOnlyList<Guid> Rejected)
{
    /// <summary>被压住规则分配的人数；一个人可能有好几段规则分配落在新区间内，条数不等于人数。</summary>
    public int OverrideRuleEmployeeCount => OverrideRule.Select(a => a.EmployeeId).Distinct().Count();
}

/// <summary>把一条已生效的手工分配收窄到 <paramref name="NewExpiry"/>，给新区间让路。</summary>
public sealed record PlannedTruncation(EmployeeAssignment Assignment, DateOnly NewExpiry);

/// <summary>把一条延伸到新区间之后的手工分配的生效日推到 <paramref name="NewEffective"/>，保留新区间之后那段。</summary>
public sealed record PlannedPostponement(EmployeeAssignment Assignment, DateOnly NewEffective);

/// <summary>新区间落在 <paramref name="Original"/> 中间时，原分配在新区间之后那段另起一条：同组、同基准日、同失效日。
/// 新区间之前那段由 <see cref="BatchAssignmentPlan.TruncateManual"/> 里的截断负责；执行时原分配会先被截断，失效日须在计划时记下。</summary>
public sealed record PlannedSplit(EmployeeAssignment Original, DateOnly EffectiveDate, DateOnly? ExpiryDate);

/// <summary>把一次批量分配与现状算成一份计划。纯函数：取数由调用方完成，预览与提交共用同一套判定。</summary>
public static class BatchAssignmentPlanner
{
    /// <param name="overlappingManual">与新区间重叠的手工分配。</param>
    /// <param name="overlappingRule">与新区间重叠的规则分配。</param>
    public static BatchAssignmentPlan Plan(IReadOnlyList<Guid> employeeIds, Guid attendanceGroupId, DateOnly effectiveDate, DateOnly? expiryDate,
        bool closeExistingManual, ILookup<Guid, EmployeeAssignment> overlappingManual, ILookup<Guid, EmployeeAssignment> overlappingRule)
    {
        // 一个人重叠就整批拒绝，避免部分员工已换组、部分没换的中间状态
        var rejected = closeExistingManual
            ? Array.Empty<Guid>()
            : employeeIds.Where(id => overlappingManual[id].Any()).ToArray();
        if (rejected.Length > 0)
            return new BatchAssignmentPlan(attendanceGroupId, effectiveDate, expiryDate,
                Array.Empty<Guid>(), Array.Empty<PlannedTruncation>(), Array.Empty<EmployeeAssignment>(), Array.Empty<PlannedPostponement>(),
                Array.Empty<PlannedSplit>(), Array.Empty<EmployeeAssignment>(), rejected);

        var create = new List<Guid>();
        var truncate = new List<PlannedTruncation>();
        var delete = new List<EmployeeAssignment>();
        var postpone = new List<PlannedPostponement>();
        var split = new List<PlannedSplit>();
        var overridden = new List<EmployeeAssignment>();

        foreach (var employeeId in employeeIds)
        {
            foreach (var assignment in overlappingManual[employeeId])
            {
                // 新区间只拿走重叠的那几天：之前的留给原分配收窄后的尾部，之后的留给原分配推迟后的开头
                var startsBefore = assignment.EffectiveDate < effectiveDate;
                var endsAfter = expiryDate is { } end && (assignment.ExpiryDate is not { } expiry || expiry > end);
                if (startsBefore) truncate.Add(new PlannedTruncation(assignment, effectiveDate.AddDays(-1)));
                if (endsAfter && startsBefore) split.Add(new PlannedSplit(assignment, expiryDate!.Value.AddDays(1), assignment.ExpiryDate));
                else if (endsAfter) postpone.Add(new PlannedPostponement(assignment, expiryDate!.Value.AddDays(1)));
                else if (!startsBefore) delete.Add(assignment);
            }
            overridden.AddRange(overlappingRule[employeeId]);
            create.Add(employeeId);
        }

        return new BatchAssignmentPlan(attendanceGroupId, effectiveDate, expiryDate, create, truncate, delete, postpone, split, overridden, rejected);
    }
}
