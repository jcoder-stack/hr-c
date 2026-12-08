using System.Threading.Tasks;

namespace JcStack.AttendanceHost.Data;

public interface IAttendanceHostDbSchemaMigrator
{
    Task MigrateAsync();
}
