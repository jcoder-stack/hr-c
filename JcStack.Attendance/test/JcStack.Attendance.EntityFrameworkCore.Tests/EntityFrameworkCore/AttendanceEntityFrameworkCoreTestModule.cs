using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DistributedLocking;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.Sqlite;
using Volo.Abp.Modularity;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.EntityFrameworkCore;

[DependsOn(
    typeof(AttendanceApplicationTestModule),
    typeof(AttendanceEntityFrameworkCoreModule),
    typeof(AbpEntityFrameworkCoreSqliteModule),
    typeof(AbpSettingManagementEntityFrameworkCoreModule)
)]
public class AttendanceEntityFrameworkCoreTestModule : AbpModule
{
    private AbpUnitTestSqliteDatabase? _database;

    public override void PreConfigureServices(ServiceConfigurationContext context)
    {
        PreConfigure<AbpSqliteOptions>(x => x.BusyTimeout = null);
    }

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.AddAlwaysDisableUnitOfWorkTransaction();
        context.Services.Replace(ServiceDescriptor.Singleton<IClock>(new FixedTestClock(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc))));
        // 结算锁只有 PostgreSQL 实现，SQLite 上应用会启动失败；替身默认拿到锁，单测可改为拿不到来模拟锁被占用
        var settlementLock = Substitute.For<ISettlementLock>();
        settlementLock.TryAcquireAsync(Arg.Any<CancellationToken>()).Returns(true);
        context.Services.Replace(ServiceDescriptor.Singleton(settlementLock));
        // 批量导入创建锁同样只有 PostgreSQL 实现；替身立即返回，单测可在回调里模拟「等锁期间别的请求已提交」
        var creationLock = Substitute.For<IBulkImportCreationLock>();
        creationLock.AcquireAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        context.Services.Replace(ServiceDescriptor.Singleton(creationLock));
        // 测试不连真实企微：替身由各用例安排返回的数据
        context.Services.Replace(ServiceDescriptor.Singleton(Substitute.For<IWeComClient>()));
        // 周期补建锁同样只有 PostgreSQL 实现；替身立即返回，单测可在回调里模拟「等锁期间别的请求已补建」
        var periodLock = Substitute.For<IPeriodCreationLock>();
        periodLock.AcquireAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        context.Services.Replace(ServiceDescriptor.Singleton(periodLock));
        var scheduleLock = Substitute.For<IScheduleGenerationLock>();
        scheduleLock.AcquireAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        context.Services.Replace(ServiceDescriptor.Singleton(scheduleLock));
        // 默认的 IAbpDistributedLock 落在进程级静态的 KeyedLock 上：并行的测试类各起一个应用却共用同一把锁，
        // worker 拿不到锁就静默跳过这一轮。每个测试应用一个键前缀，锁只在本应用内互斥，与线上一个进程一个应用一致
        Configure<AbpDistributedLockOptions>(options => options.KeyPrefix = $"test-{Guid.NewGuid():N}:");

        _database = new AbpUnitTestSqliteDatabase();
        _database.CreateTables(
            new AttendanceDbContext(new DbContextOptionsBuilder<AttendanceDbContext>().UseSqlite(_database.ConnectionString).Options),
            new SettingManagementDbContext(new DbContextOptionsBuilder<SettingManagementDbContext>().UseSqlite(_database.ConnectionString).Options));

        Configure<AbpDbConnectionOptions>(options =>
        {
            options.ConnectionStrings.Default = _database.ConnectionString;
        });

        Configure<AbpDbContextOptions>(options =>
        {
            options.Configure(configurationContext =>
            {
                configurationContext.UseSqlite();
            });
        });
    }

    public override void OnApplicationShutdown(ApplicationShutdownContext context)
    {
        _database?.Dispose();
    }
}
