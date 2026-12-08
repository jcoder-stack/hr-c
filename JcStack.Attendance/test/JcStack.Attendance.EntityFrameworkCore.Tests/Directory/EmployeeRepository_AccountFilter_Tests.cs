using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

/// <summary>企微账号是导出里唯一稳定的键，按账号找人要和按姓名一样好使。</summary>
public class EmployeeRepository_AccountFilter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeAppService _employees;
    private readonly IEmployeeRepository _repository;
    private readonly EmployeeManager _manager;

    public EmployeeRepository_AccountFilter_Tests()
    {
        _employees = GetRequiredService<IEmployeeAppService>();
        _repository = GetRequiredService<IEmployeeRepository>();
        _manager = GetRequiredService<EmployeeManager>();
    }

    [Fact]
    public async Task Filter_Should_Match_The_WeCom_Account()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(await _manager.CreateAsync(null, "账号测试甲", ExternalIdProvider.WeCom, "acct-filter-01"), autoSave: true);
            await _repository.InsertAsync(await _manager.CreateAsync(null, "账号测试乙", ExternalIdProvider.WeCom, "other-99"), autoSave: true);
        });

        var byAccount = await _employees.GetListAsync(new GetEmployeeListInput { Filter = "acct-filter" });
        var byName = await _employees.GetListAsync(new GetEmployeeListInput { Filter = "账号测试乙" });

        byAccount.Items.Select(e => e.Name).ShouldBe(new[] { "账号测试甲" });
        byName.Items.Select(e => e.Name).ShouldBe(new[] { "账号测试乙" });
    }
}
