using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.Sqlite;
using Volo.Abp.FeatureManagement;
using Volo.Abp.Modularity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;

namespace JcStack.AttendanceHost.EntityFrameworkCore;

[DependsOn(
    typeof(AttendanceHostApplicationTestModule),
    typeof(AttendanceHostEntityFrameworkCoreModule),
    typeof(AbpEntityFrameworkCoreSqliteModule)
)]
public class AttendanceHostEntityFrameworkCoreTestModule : AbpModule
{
    private AbpUnitTestSqliteDatabase? _database;

    public override void PreConfigureServices(ServiceConfigurationContext context)
    {
        PreConfigure<AbpSqliteOptions>(x => x.BusyTimeout = null);
    }

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        Configure<FeatureManagementOptions>(options =>
        {
            options.SaveStaticFeaturesToDatabase = false;
            options.IsDynamicFeatureStoreEnabled = false;
        });
        Configure<PermissionManagementOptions>(options =>
        {
            options.SaveStaticPermissionsToDatabase = false;
            options.IsDynamicPermissionStoreEnabled = false;
        });
        context.Services.AddAlwaysDisableUnitOfWorkTransaction();
        // 结算锁只有 PostgreSQL 实现，SQLite 上宿主会启动失败；换成总能拿到锁的替身
        var settlementLock = Substitute.For<ISettlementLock>();
        settlementLock.TryAcquireAsync(Arg.Any<CancellationToken>()).Returns(true);
        context.Services.Replace(ServiceDescriptor.Singleton(settlementLock));
        var creationLock = Substitute.For<IBulkImportCreationLock>();
        creationLock.AcquireAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        context.Services.Replace(ServiceDescriptor.Singleton(creationLock));
        var periodLock = Substitute.For<IPeriodCreationLock>();
        periodLock.AcquireAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        context.Services.Replace(ServiceDescriptor.Singleton(periodLock));
        var scheduleLock = Substitute.For<IScheduleGenerationLock>();
        scheduleLock.AcquireAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        context.Services.Replace(ServiceDescriptor.Singleton(scheduleLock));

        ConfigureInMemorySqlite(context.Services);

    }

    private void ConfigureInMemorySqlite(IServiceCollection services)
    {
        _database = new AbpUnitTestSqliteDatabase();
        _database.CreateTables(
            new AttendanceHostDbContext(new DbContextOptionsBuilder<AttendanceHostDbContext>().UseSqlite(_database.ConnectionString).Options));

        services.Configure<AbpDbConnectionOptions>(options =>
        {
            options.ConnectionStrings.Default = _database.ConnectionString;
        });

        services.Configure<AbpDbContextOptions>(options =>
        {
            options.Configure(context =>
            {
                context.UseSqlite();
            });
        });
    }

    public override void OnApplicationShutdown(ApplicationShutdownContext context)
    {
        _database?.Dispose();
    }
}
