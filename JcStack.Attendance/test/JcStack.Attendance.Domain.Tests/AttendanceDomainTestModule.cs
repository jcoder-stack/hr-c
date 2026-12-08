using Volo.Abp.BackgroundJobs;
using Volo.Abp.Modularity;

namespace JcStack.Attendance;

[DependsOn(
    typeof(AttendanceDomainModule),
    typeof(AbpBackgroundJobsModule),
    typeof(AttendanceTestBaseModule)
)]
public class AttendanceDomainTestModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        // 用真实的内存作业存储让排队守卫有东西可读；作业执行关掉，否则后台工作者会在用例中途真的把排队作业跑掉
        Configure<AbpBackgroundJobOptions>(o => o.IsJobExecutionEnabled = false);
    }
}
