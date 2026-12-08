using System;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

public class EfCoreSettlementLock : ISettlementLock, ITransientDependency
{
    // 固定盐值区分本模块的建议锁 key，避免与其他模块偶然撞号；租户号拼进低 32 位做区分
    private const long LockKeySalt = 0x4A43_5354;

    private readonly IDbContextProvider<IAttendanceDbContext> _dbContextProvider;
    private readonly ICurrentTenant _currentTenant;

    public EfCoreSettlementLock(IDbContextProvider<IAttendanceDbContext> dbContextProvider, ICurrentTenant currentTenant)
    {
        _dbContextProvider = dbContextProvider;
        _currentTenant = currentTenant;
    }

    public virtual async Task<bool> TryAcquireAsync(CancellationToken cancellationToken = default)
    {
        var db = await _dbContextProvider.GetDbContextAsync();
        EnsureSupported(db.Database.ProviderName);
        var key = (LockKeySalt << 32) | (uint)(_currentTenant.Id?.GetHashCode() ?? 0);
        return await db.Database.SqlQueryRaw<bool>("SELECT pg_try_advisory_xact_lock({0}) AS \"Value\"", key).SingleAsync(cancellationToken);
    }

    /// <summary>校验当前数据库能提供这把锁，供宿主启动时调用；只读提供者名、不连库，须在工作单元内调用。</summary>
    public virtual async Task EnsureDatabaseSupportedAsync()
    {
        var db = await _dbContextProvider.GetDbContextAsync();
        EnsureSupported(db.Database.ProviderName);
    }

    // 换了数据库还放行，封账与发起重算的互斥会静默失效；宁可报错
    private static void EnsureSupported(string? providerName)
    {
        if (!IsPostgreSql(providerName))
            throw new AbpException($"{nameof(EfCoreSettlementLock)} 依赖 PostgreSQL 建议锁，当前数据库提供者为 {providerName ?? "未知"}；换用其他数据库需要替换 {nameof(ISettlementLock)} 的实现。");
    }

    /// <summary>Npgsql 的 EF 提供者名是 "Npgsql.EntityFrameworkCore.PostgreSQL"，以 PostgreSQL 结尾而非 Npgsql，只能按子串判断。</summary>
    public static bool IsPostgreSql(string? providerName) => providerName != null && providerName.Contains("Npgsql", StringComparison.Ordinal);
}
