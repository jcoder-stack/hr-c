using JcStack.AttendanceHost.EntityFrameworkCore;
using Volo.Abp.Autofac;
using Volo.Abp.Modularity;

namespace JcStack.AttendanceHost.DbMigrator;

[DependsOn(
    typeof(AbpAutofacModule),
    typeof(AttendanceHostEntityFrameworkCoreModule),
    typeof(AttendanceHostApplicationContractsModule)
)]
public class AttendanceHostDbMigratorModule : AbpModule
{
}
