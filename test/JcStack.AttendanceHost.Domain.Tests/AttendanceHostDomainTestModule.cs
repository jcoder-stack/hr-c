using Volo.Abp.Modularity;

namespace JcStack.AttendanceHost;

[DependsOn(
    typeof(AttendanceHostDomainModule),
    typeof(AttendanceHostTestBaseModule)
)]
public class AttendanceHostDomainTestModule : AbpModule
{

}
