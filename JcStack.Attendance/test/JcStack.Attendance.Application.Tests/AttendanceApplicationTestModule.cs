using System.Threading;
using JcStack.Attendance.Calculation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Modularity;
using Volo.Abp.Users;

namespace JcStack.Attendance;

[DependsOn(
    typeof(AttendanceApplicationModule),
    typeof(AttendanceDomainTestModule)
    )]
public class AttendanceApplicationTestModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.Replace(ServiceDescriptor.Transient<IBackgroundJobManager, ImmediateBackgroundJobManager>());
        context.Services.AddSingleton(CreateUserLookup());
    }

    // 模块测试不引入 Identity，没有真实的用户查找实现；这里只为已知 id 备一个名字
    private static IExternalUserLookupServiceProvider CreateUserLookup()
    {
        var user = Substitute.For<IUserData>();
        user.Id.Returns(AttendanceTestData.CurrentUserId);
        user.UserName.Returns("hr");
        user.Name.Returns(AttendanceTestData.CurrentUserName);

        var lookup = Substitute.For<IExternalUserLookupServiceProvider>();
        lookup.FindByIdAsync(AttendanceTestData.CurrentUserId, Arg.Any<CancellationToken>()).Returns(user);
        return lookup;
    }
}
