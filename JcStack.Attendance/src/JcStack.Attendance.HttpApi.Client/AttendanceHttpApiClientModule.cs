using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Http.Client;
using Volo.Abp.Modularity;
using Volo.Abp.VirtualFileSystem;

namespace JcStack.Attendance;

[DependsOn(
    typeof(AttendanceApplicationContractsModule),
    typeof(AbpHttpClientModule))]
public class AttendanceHttpApiClientModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.AddHttpClientProxies(
            typeof(AttendanceApplicationContractsModule).Assembly,
            AttendanceRemoteServiceConsts.RemoteServiceName
        );

        Configure<AbpVirtualFileSystemOptions>(options =>
        {
            options.FileSets.AddEmbedded<AttendanceHttpApiClientModule>();
        });

    }
}
