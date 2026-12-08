using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.McpKeys;

/// <summary>个人 MCP 密钥：持有者凭它经 MCP 以本人身份访问系统。库里只存哈希，明文只在创建时出现一次。</summary>
public class McpKey : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid UserId { get; private set; }
    public virtual string Name { get; private set; } = null!;
    public virtual string KeyHash { get; private set; } = null!;
    public virtual string Prefix { get; private set; } = null!;

    /// <summary>为空即永不过期。</summary>
    public virtual DateTime? ExpiresAt { get; private set; }
    public virtual DateTime? LastUsedAt { get; private set; }
    public virtual DateTime? RevokedAt { get; private set; }
    public virtual Guid? RevokedBy { get; private set; }

    protected McpKey() { }

    public McpKey(Guid id, Guid? tenantId, Guid userId, string name, string keyHash, string prefix, DateTime? expiresAt) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        UserId = userId;
        Name = Check.NotNullOrWhiteSpace(name, nameof(name), AttendanceConsts.MaxNameLength).Trim();
        KeyHash = Check.NotNullOrWhiteSpace(keyHash, nameof(keyHash), McpKeyConsts.HashLength);
        Prefix = Check.NotNullOrWhiteSpace(prefix, nameof(prefix), McpKeyConsts.PrefixLength);
        ExpiresAt = expiresAt;
    }

    public virtual McpKeyStatus StatusAt(DateTime now)
    {
        if (RevokedAt.HasValue)
        {
            return McpKeyStatus.Revoked;
        }
        return ExpiresAt.HasValue && ExpiresAt.Value <= now ? McpKeyStatus.Expired : McpKeyStatus.Usable;
    }

    /// <summary>重复撤销不报错，保留第一次的撤销人与时间。</summary>
    public virtual void Revoke(Guid? by, DateTime at)
    {
        if (RevokedAt.HasValue)
        {
            return;
        }
        RevokedAt = at;
        RevokedBy = by;
    }

    /// <summary>还能用的密钥不能删，先撤销；撤销或过期后才能从列表里拿掉。</summary>
    public virtual void EnsureDeletable(DateTime now)
    {
        if (StatusAt(now) == McpKeyStatus.Usable)
        {
            throw new BusinessException(AttendanceErrorCodes.McpKeyUsableCannotBeDeleted).WithData("Name", Name);
        }
    }

    public virtual void MarkUsed(DateTime at) => LastUsedAt = at;
}
