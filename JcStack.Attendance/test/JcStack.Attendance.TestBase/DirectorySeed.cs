using System;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Uow;

namespace JcStack.Attendance;

/// <summary>员工只由花名册建立；依赖企微 fixture 的测试在导入打卡 / 审批前先用它建档。</summary>
public static class DirectorySeed
{
    public static async Task SeedWeComAsync(IServiceProvider services, params string[] accounts)
    {
        var uowManager = services.GetRequiredService<IUnitOfWorkManager>();
        var repository = services.GetRequiredService<IEmployeeRepository>();
        using var uow = uowManager.Begin(requiresNew: true);
        foreach (var account in accounts)
        {
            var employee = new Employee(Guid.NewGuid(), null, account);
            employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
            await repository.InsertAsync(employee);
        }
        await uow.CompleteAsync();
    }
}
