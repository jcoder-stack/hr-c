using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Features;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Services;
using Volo.Abp.Features;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.McpKeys;

public class McpKeyManager : DomainService
{
    private readonly IMcpKeyRepository _keys;
    private readonly IFeatureChecker _features;
    private readonly IDataFilter _dataFilter;

    public McpKeyManager(IMcpKeyRepository keys, IFeatureChecker features, IDataFilter dataFilter)
    {
        _keys = keys;
        _features = features;
        _dataFilter = dataFilter;
    }

    /// <summary>生成密钥；返回的明文只此一次，调用方负责入库并把明文交给用户。</summary>
    public virtual async Task<(McpKey Key, string PlainKey)> CreateAsync(Guid userId, string name, DateTime? expiresAt, CancellationToken cancellationToken = default)
    {
        var now = Clock.Now;
        if (expiresAt.HasValue && expiresAt.Value <= now)
        {
            throw new BusinessException(AttendanceErrorCodes.McpKeyExpiryInPast);
        }

        var max = await _features.GetAsync<int>(AttendanceFeatures.McpKeys.MaxPerUser);
        if (await _keys.CountUsableAsync(userId, now, cancellationToken) >= max)
        {
            throw new BusinessException(AttendanceErrorCodes.McpKeyLimitReached).WithData("Max", max);
        }

        var trimmed = Check.NotNullOrWhiteSpace(name, nameof(name)).Trim();
        if (await _keys.NameInUseAsync(userId, trimmed, cancellationToken))
        {
            throw new BusinessException(AttendanceErrorCodes.McpKeyNameAlreadyExists).WithData("Name", trimmed);
        }

        var plain = NewPlainKey();
        var key = new McpKey(GuidGenerator.Create(), CurrentTenant.Id, userId, trimmed, HashOf(plain), plain[..McpKeyConsts.PrefixLength], expiresAt);
        return (key, plain);
    }

    /// <summary>换令牌的请求是匿名的、落在宿主侧，所以跨租户按哈希找；找不到、已撤销、已过期都返回 null，调用方统一当无效处理。</summary>
    public virtual async Task<McpKey?> FindUsableAsync(string plainKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(plainKey) || !plainKey.StartsWith(McpKeyConsts.KeyPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        McpKey? key;
        using (_dataFilter.Disable<IMultiTenant>())
        {
            key = await _keys.FindByHashAsync(HashOf(plainKey), cancellationToken);
        }
        return key != null && key.StatusAt(Clock.Now) == McpKeyStatus.Usable ? key : null;
    }

    /// <summary>密钥本身有 256 位随机熵，用不着 bcrypt 这类慢哈希。</summary>
    public static string HashOf(string plainKey)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plainKey))).ToLowerInvariant();

    private static string NewPlainKey()
        => McpKeyConsts.KeyPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
