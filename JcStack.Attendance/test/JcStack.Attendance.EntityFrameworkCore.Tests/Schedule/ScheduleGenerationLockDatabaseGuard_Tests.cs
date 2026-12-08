using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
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

namespace JcStack.Attendance.Schedule;

/// <summary>排班生成锁只有 PostgreSQL 实现；换了数据库必须大声失败，放行会让并发生成写出重复排班。</summary>
public class ScheduleGenerationLockDatabaseGuard_Tests : AttendanceEntityFrameworkCoreTestBase
{
    [Fact]
    public async Task AcquireAsync_Throws_On_A_Database_Other_Than_PostgreSql()
    {
        // 测试模块把 IScheduleGenerationLock 换成了替身，这里直接取真实实现
        var scheduleLock = GetRequiredService<EfCoreScheduleGenerationLock>();

        var ex = await Should.ThrowAsync<AbpException>(() => WithUnitOfWorkAsync(() => scheduleLock.AcquireAsync(new[] { Guid.NewGuid() })));

        ex.Message.ShouldContain("Sqlite");
    }

    // 其余三把锁换成替身，单独证明这把锁自己也有启动检查
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Application_Fails_To_Start_When_The_PostgreSql_Schedule_Generation_Lock_Meets_Another_Database(bool initializeAsync)
    {
        var ex = await Should.ThrowAsync<Exception>(async () =>
        {
            using var app = await AbpApplicationFactory.CreateAsync<SqliteWithRealScheduleLockModule>(o => o.UseAutofac());
            if (initializeAsync) await app.InitializeAsync();
            else app.Initialize();
        });

        FindAbpException(ex).Message.ShouldContain(nameof(IScheduleGenerationLock));
    }

    private static AbpException FindAbpException(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e is AbpException abp && e.Message.Contains(nameof(IScheduleGenerationLock))) return abp;
        throw new ShouldAssertException($"没有找到排班生成锁的启动检查异常：{ex}");
    }

    [DependsOn(typeof(AbpAutofacModule), typeof(AttendanceEntityFrameworkCoreModule), typeof(AbpEntityFrameworkCoreSqliteModule))]
    private class SqliteWithRealScheduleLockModule : AbpModule
    {
        public override void ConfigureServices(ServiceConfigurationContext context)
        {
            Configure<AbpBackgroundJobOptions>(o => o.IsJobExecutionEnabled = false);
            Configure<AbpBackgroundWorkerOptions>(o => o.IsEnabled = false);
            Configure<AbpDbConnectionOptions>(o => o.ConnectionStrings.Default = "Data Source=:memory:");
            Configure<AbpDbContextOptions>(o => o.Configure(c => c.UseSqlite()));
            context.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<ISettlementLock>()));
            context.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<IBulkImportCreationLock>()));
            context.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<IPeriodCreationLock>()));
        }
    }
}
