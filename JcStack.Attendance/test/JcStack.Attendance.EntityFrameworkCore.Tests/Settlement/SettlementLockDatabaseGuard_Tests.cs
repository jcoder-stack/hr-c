using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Autofac;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.Sqlite;
using Volo.Abp.Modularity;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>结算锁只有 PostgreSQL 实现；换了数据库必须大声失败，放行会让封账与发起重算的互斥静默失效。</summary>
public class SettlementLockDatabaseGuard_Tests : AttendanceEntityFrameworkCoreTestBase
{
    [Fact]
    public async Task TryAcquireAsync_Throws_On_A_Database_Other_Than_PostgreSql()
    {
        // 测试模块把 ISettlementLock 换成了替身，这里直接取真实实现
        var settlementLock = GetRequiredService<EfCoreSettlementLock>();

        var ex = await Should.ThrowAsync<AbpException>(() => WithUnitOfWorkAsync(() => settlementLock.TryAcquireAsync()));

        ex.Message.ShouldContain("Sqlite");
    }

    // 宿主走异步初始化，ABP 集成测试基类走同步初始化，两条入口都要查
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Application_Fails_To_Start_When_The_PostgreSql_Lock_Meets_Another_Database(bool initializeAsync)
    {
        var ex = await Should.ThrowAsync<Exception>(async () =>
        {
            using var app = await AbpApplicationFactory.CreateAsync<SqliteWithRealSettlementLockModule>(o => o.UseAutofac());
            if (initializeAsync) await app.InitializeAsync();
            else app.Initialize();
        });

        FindAbpException(ex).Message.ShouldContain(nameof(ISettlementLock));
    }

    private static AbpException FindAbpException(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e is AbpException abp && e.Message.Contains(nameof(ISettlementLock))) return abp;
        throw new ShouldAssertException($"没有找到结算锁的启动检查异常：{ex}");
    }

    [DependsOn(typeof(AbpAutofacModule), typeof(AttendanceEntityFrameworkCoreModule), typeof(AbpEntityFrameworkCoreSqliteModule))]
    private class SqliteWithRealSettlementLockModule : AbpModule
    {
        public override void ConfigureServices(ServiceConfigurationContext context)
        {
            Configure<AbpBackgroundJobOptions>(o => o.IsJobExecutionEnabled = false);
            Configure<AbpBackgroundWorkerOptions>(o => o.IsEnabled = false);
            Configure<AbpDbConnectionOptions>(o => o.ConnectionStrings.Default = "Data Source=:memory:");
            Configure<AbpDbContextOptions>(o => o.Configure(c => c.UseSqlite()));
        }
    }
}
