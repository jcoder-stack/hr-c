using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain;
using Volo.Abp.Features;
using Volo.Abp.Modularity;

namespace JcStack.Attendance;

// ScheduleHorizonWorker 与 AssignmentRuleDateWorker 的注册放在宿主的 HttpApi.Host 模块，不放这里：DbMigrator 与集成测试宿主也依赖本模块，
// 若在此注册，RunOnStart 会让它们在建表之前就去查询排班表
[DependsOn(
    typeof(AbpDddDomainModule),
    typeof(AbpBackgroundJobsAbstractionsModule),
    typeof(AbpBackgroundJobsModule),
    typeof(AbpBlobStoringModule),
    typeof(AbpFeaturesModule),
    typeof(AttendanceDomainSharedModule)
)]
public class AttendanceDomainModule : AbpModule
{
}
