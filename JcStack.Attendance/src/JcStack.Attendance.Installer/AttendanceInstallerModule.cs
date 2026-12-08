using Volo.Abp.Modularity;
using Volo.Abp.VirtualFileSystem;

namespace JcStack.Attendance;

[DependsOn(
    typeof(AbpVirtualFileSystemModule)
    )]
public class AttendanceInstallerModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        Configure<AbpVirtualFileSystemOptions>(options =>
        {
            options.FileSets.AddEmbedded<AttendanceInstallerModule>();
        });
    }
}
