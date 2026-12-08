using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Sync;

/// <summary>企微通讯录成员的在册记录：账号最后一次出现的时间，以及它被发现不见的时间。</summary>
public class WeComMemberPresence : AggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string Account { get; private set; } = null!;
    public virtual DateTime FirstSeenAtUtc { get; private set; }
    public virtual DateTime LastSeenAtUtc { get; private set; }
    public virtual DateTime? MissingSinceUtc { get; private set; }

    protected WeComMemberPresence() { }

    public WeComMemberPresence(Guid id, Guid? tenantId, string account, DateTime seenAtUtc) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        Account = Check.NotNullOrWhiteSpace(account, nameof(account), AttendanceConsts.MaxCodeLength);
        FirstSeenAtUtc = seenAtUtc;
        LastSeenAtUtc = seenAtUtc;
    }

    /// <summary>这次通讯录里有该账号：更新最后出现时间，并清掉「不见」标记。</summary>
    public virtual void Seen(DateTime nowUtc)
    {
        LastSeenAtUtc = nowUtc;
        MissingSinceUtc = null;
    }

    /// <summary>这次通讯录里没有该账号：只记第一次发现的时间，之后不覆盖。</summary>
    public virtual void Missing(DateTime nowUtc)
    {
        MissingSinceUtc ??= nowUtc;
    }
}
