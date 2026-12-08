using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using JcStack.AttendanceHost.Data;
using Volo.Abp.DependencyInjection;

namespace JcStack.AttendanceHost.EntityFrameworkCore;

public class EntityFrameworkCoreAttendanceHostDbSchemaMigrator
    : IAttendanceHostDbSchemaMigrator, ITransientDependency
{
    private readonly IServiceProvider _serviceProvider;

    public EntityFrameworkCoreAttendanceHostDbSchemaMigrator(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task MigrateAsync()
    {
        /* We intentionally resolving the AttendanceHostDbContext
         * from IServiceProvider (instead of directly injecting it)
         * to properly get the connection string of the current tenant in the
         * current scope.
         */

        await _serviceProvider
            .GetRequiredService<AttendanceHostDbContext>()
            .Database
            .MigrateAsync();
    }
}
