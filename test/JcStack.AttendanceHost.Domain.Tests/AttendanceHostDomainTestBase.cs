using Volo.Abp.Modularity;

namespace JcStack.AttendanceHost;

/* Inherit from this class for your domain layer tests. */
public abstract class AttendanceHostDomainTestBase<TStartupModule> : AttendanceHostTestBase<TStartupModule>
    where TStartupModule : IAbpModule
{

}
