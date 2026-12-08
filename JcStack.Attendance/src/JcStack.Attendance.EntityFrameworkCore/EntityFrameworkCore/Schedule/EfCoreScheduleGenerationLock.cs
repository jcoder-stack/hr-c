using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Settlement;
using Microsoft.EntityFrameworkCore;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class EfCoreScheduleGenerationLock : IScheduleGenerationLock, ITransientDependency
{
    // 固定盐值区分本模块的建议锁 key，避免与结算锁等其他锁撞号；员工号拼进低 32 位，撞号只会多等一会儿
    private const long LockKeySalt = 0x4A43_5347;

    private readonly IDbContextProvider<IAttendanceDbContext> _dbContextProvider;

    public EfCoreScheduleGenerationLock(IDbContextProvider<IAttendanceDbContext> dbContextProvider)
    {
        _dbContextProvider = dbContextProvider;
    }

    public virtual async Task AcquireAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return;
        var db = await _dbContextProvider.GetDbContextAsync();
        EnsureSupported(db.Database.ProviderName);
        // 没有事务时建议锁在语句结束就释放，互斥会静默失效
        if (db.Database.CurrentTransaction == null)
            throw new AbpException($"{nameof(EfCoreScheduleGenerationLock)} 必须在事务性工作单元内调用。");
        var keys = employeeIds.Select(id => (LockKeySalt << 32) | (uint)id.GetHashCode()).Distinct().ToArray();
        // 两次生成的员工集合可能交叠，必须按同一顺序取锁，否则互相等待成死锁
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(k) FROM (SELECT unnest({0}) AS k ORDER BY 1) AS ordered", new object[] { keys }, cancellationToken);
    }

    /// <summary>校验当前数据库能提供这把锁，供宿主启动时调用；只读提供者名、不连库，须在工作单元内调用。</summary>
    public virtual async Task EnsureDatabaseSupportedAsync()
    {
        var db = await _dbContextProvider.GetDbContextAsync();
        EnsureSupported(db.Database.ProviderName);
    }

    private static void EnsureSupported(string? providerName)
    {
        if (!EfCoreSettlementLock.IsPostgreSql(providerName))
            throw new AbpException($"{nameof(EfCoreScheduleGenerationLock)} 依赖 PostgreSQL 建议锁，当前数据库提供者为 {providerName ?? "未知"}；换用其他数据库需要替换 {nameof(IScheduleGenerationLock)} 的实现。");
    }
}
