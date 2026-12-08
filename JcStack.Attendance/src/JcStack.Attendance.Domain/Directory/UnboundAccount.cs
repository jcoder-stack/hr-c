using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

/// <summary>导入遇到过、但还没能落到具体员工的企微账号；HR 在这里把它绑定到员工，或标记忽略。</summary>
public class UnboundAccount : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    /// <summary>单个账号保留的最近姓名数：够 HR 判断这是不是同一个人改过昵称，不需要完整历史。</summary>
    private const int MaxSeenNames = 10;

    public virtual Guid? TenantId { get; protected set; }
    public virtual string Account { get; private set; } = null!;
    private readonly List<string> _seenNames = new();
    public virtual IReadOnlyList<string> SeenNames => _seenNames;
    public virtual DateOnly FirstSeen { get; private set; }
    public virtual DateOnly LastSeen { get; private set; }
    public virtual UnboundAccountReason Reason { get; private set; }
    public virtual UnboundAccountStatus Status { get; private set; }
    public virtual Guid? BoundEmployeeId { get; private set; }
    /// <summary>HR 解绑过这个账号：按姓名自动绑定曾把它绑错人，之后只能由 HR 手动绑定。</summary>
    public virtual bool AutoBindBlocked { get; private set; }

    protected UnboundAccount() { }

    public UnboundAccount(Guid id, Guid? tenantId, string account, IEnumerable<string> names, DateOnly firstSeen, DateOnly lastSeen, UnboundAccountReason reason) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        Account = Check.NotNullOrWhiteSpace(account, nameof(account), AttendanceConsts.MaxCodeLength).Trim();
        Status = UnboundAccountStatus.Pending;
        FirstSeen = firstSeen;
        LastSeen = lastSeen;
        MergeNames(names);
        Reason = reason;
    }

    /// <summary>合入一次新观测：扩展日期区间、补充见过的姓名；账号一旦绑定，原因不再随后续观测改变。</summary>
    public virtual UnboundAccount Observe(IEnumerable<string> names, DateOnly from, DateOnly to, UnboundAccountReason reason)
    {
        MergeNames(names);
        if (from < FirstSeen) FirstSeen = from;
        if (to > LastSeen) LastSeen = to;
        if (Status != UnboundAccountStatus.Bound) Reason = reason;
        return this;
    }

    private void MergeNames(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            var trimmed = name?.Trim();
            if (string.IsNullOrEmpty(trimmed) || _seenNames.Contains(trimmed, StringComparer.Ordinal)) continue;
            _seenNames.Add(trimmed);
        }
        while (_seenNames.Count > MaxSeenNames) _seenNames.RemoveAt(0);
    }

    public virtual UnboundAccount Ignore()
    {
        if (Status == UnboundAccountStatus.Bound) throw new BusinessException(AttendanceErrorCodes.UnboundAccountAlreadyBound);
        if (Status == UnboundAccountStatus.Ignored) throw new BusinessException(AttendanceErrorCodes.UnboundAccountAlreadyIgnored);
        Status = UnboundAccountStatus.Ignored;
        return this;
    }

    public virtual UnboundAccount MarkBound(Guid employeeId)
    {
        Status = UnboundAccountStatus.Bound;
        BoundEmployeeId = employeeId;
        return this;
    }

    /// <summary>HR 手动绑定：人是 HR 亲自选的，不再需要挡着自动绑定。</summary>
    public virtual UnboundAccount MarkBoundManually(Guid employeeId)
    {
        AutoBindBlocked = false;
        return MarkBound(employeeId);
    }

    /// <summary>HR 解绑：多半是自动绑定绑错了人，同名的员工还在花名册里，不挡住的话下次导入又会绑回去。</summary>
    public virtual UnboundAccount Unbind()
    {
        AutoBindBlocked = true;
        Reason = UnboundAccountReason.UnboundByHr;
        return Reopen();
    }

    /// <summary>员工解绑后账号回到待处理，等着被重新绑定或忽略。</summary>
    public virtual UnboundAccount Reopen()
    {
        Status = UnboundAccountStatus.Pending;
        BoundEmployeeId = null;
        return this;
    }
}
