using Volo.Abp.Modularity;

namespace JcStack.AttendanceHost;

[DependsOn(
    typeof(AttendanceHostApplicationModule),
    typeof(AttendanceHostDomainTestModule)
)]
public class AttendanceHostApplicationTestModule : AbpModule
{

}
