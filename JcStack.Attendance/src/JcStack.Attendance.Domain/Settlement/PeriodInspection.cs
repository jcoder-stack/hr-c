using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

/// <summary>一个周期的巡检快照，一租户一周期一行，每次巡检整体覆盖。</summary>
public class PeriodInspection : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string PeriodCode { get; private set; } = default!;
    public virtual DateTime InspectedAtUtc { get; private set; }
    /// <summary>排班探测失败：计数不完整，但仍作为事实记录下来供工作台标注。</summary>
    public virtual bool ProbeFailed { get; private set; }
    public virtual int IssueDays { get; private set; }
    /// <summary>按异常类型统计涉及的员工数（去重）。一人可能命中多类，各值之和可能大于 <see cref="IssueEmployees"/>。</summary>
    public virtual Dictionary<AttendanceIssueFlags, int> IssueTypeCounts { get; private set; } = EmptyIssueTypeCounts();
    /// <summary>异常日涉及的员工数（去重），与 <see cref="IssueDays"/> 不同口径：一人多天只算一个人。</summary>
    public virtual int IssueEmployees { get; private set; }
    /// <summary>每个 <see cref="SetupIssueType"/> 成员都有键，缺失的补 0。</summary>
    public virtual Dictionary<SetupIssueType, int> SetupIssueCounts { get; private set; } = EmptyCounts();

    protected PeriodInspection() { }

    public PeriodInspection(Guid id, Guid? tenantId, string periodCode) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        PeriodCode = Check.NotNullOrWhiteSpace(periodCode, nameof(periodCode), AttendanceConsts.PeriodCodeLength);
    }

    /// <summary>整体覆盖快照；巡检是全量重算，不做增量合并。</summary>
    public virtual void Record(DateTime nowUtc, bool probeFailed, int issueDays, int issueEmployees,
        IReadOnlyDictionary<AttendanceIssueFlags, int> issueTypeCounts, IReadOnlyDictionary<SetupIssueType, int> setupIssueCounts)
    {
        Check.NotNull(issueTypeCounts, nameof(issueTypeCounts));
        Check.NotNull(setupIssueCounts, nameof(setupIssueCounts));
        InspectedAtUtc = nowUtc;
        ProbeFailed = probeFailed;
        IssueDays = CheckNotNegative(issueDays, nameof(issueDays));
        IssueEmployees = CheckNotNegative(issueEmployees, nameof(issueEmployees));
        var types = EmptyIssueTypeCounts();
        foreach (var (type, count) in issueTypeCounts)
            if (types.ContainsKey(type)) types[type] = CheckNotNegative(count, nameof(issueTypeCounts));
        IssueTypeCounts = types;
        var counts = EmptyCounts();
        foreach (var (type, count) in setupIssueCounts)
            counts[type] = CheckNotNegative(count, nameof(setupIssueCounts));
        SetupIssueCounts = counts;
    }

    private static Dictionary<SetupIssueType, int> EmptyCounts()
        => Enum.GetValues<SetupIssueType>().ToDictionary(t => t, _ => 0);

    /// <summary>None 不是一种异常，不给它留键。</summary>
    private static Dictionary<AttendanceIssueFlags, int> EmptyIssueTypeCounts()
        => Enum.GetValues<AttendanceIssueFlags>().Where(f => f != AttendanceIssueFlags.None).ToDictionary(f => f, _ => 0);

    private static int CheckNotNegative(int value, string paramName)
        => value >= 0 ? value : throw new ArgumentOutOfRangeException(paramName, value, "Count cannot be negative.");
}
