using Volo.Abp.Modularity;

namespace JcStack.AttendanceHost;

public abstract class AttendanceHostApplicationTestBase<TStartupModule> : AttendanceHostTestBase<TStartupModule>
    where TStartupModule : IAbpModule
{

}
