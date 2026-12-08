using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace JcStack.AttendanceHost.Data;

/* This is used if database provider does't define
 * IAttendanceHostDbSchemaMigrator implementation.
 */
public class NullAttendanceHostDbSchemaMigrator : IAttendanceHostDbSchemaMigrator, ITransientDependency
{
    public Task MigrateAsync()
    {
        return Task.CompletedTask;
    }
}
