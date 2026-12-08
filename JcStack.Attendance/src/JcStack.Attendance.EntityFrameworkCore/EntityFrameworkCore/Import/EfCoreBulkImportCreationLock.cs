using System;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Settlement;
using Microsoft.EntityFrameworkCore;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

public class EfCoreBulkImportCreationLock : IBulkImportCreationLock, ITransientDependency
{
    // 固定盐值区分本模块的建议锁 key，避免与结算锁等其他锁撞号；租户号拼进低 32 位做区分
    private const long LockKeySalt = 0x4A43_4249;

    private readonly IDbContextProvider<IAttendanceDbContext> _dbContextProvider;
    private readonly ICurrentTenant _currentTenant;

    public EfCoreBulkImportCreationLock(IDbContextProvider<IAttendanceDbContext> dbContextProvider, ICurrentTenant currentTenant)
    {
        _dbContextProvider = dbContextProvider;
        _currentTenant = currentTenant;
    }

    public virtual async Task AcquireAsync(CancellationToken cancellationToken = default)
    {
        var db = await _dbContextProvider.GetDbContextAsync();
        EnsureSupported(db.Database.ProviderName);
        var key = (LockKeySalt << 32) | (uint)(_currentTenant.Id?.GetHashCode() ?? 0);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", new object[] { key }, cancellationToken);
    }

    /// <summary>校验当前数据库能提供这把锁，供宿主启动时调用；只读提供者名、不连库，须在工作单元内调用。</summary>
    public virtual async Task EnsureDatabaseSupportedAsync()
    {
        var db = await _dbContextProvider.GetDbContextAsync();
        EnsureSupported(db.Database.ProviderName);
    }

    // 换了数据库还放行，重复提交就能建出两个未结束任务；宁可报错
    private static void EnsureSupported(string? providerName)
    {
        if (!EfCoreSettlementLock.IsPostgreSql(providerName))
            throw new AbpException($"{nameof(EfCoreBulkImportCreationLock)} 依赖 PostgreSQL 建议锁，当前数据库提供者为 {providerName ?? "未知"}；换用其他数据库需要替换 {nameof(IBulkImportCreationLock)} 的实现。");
    }
}
