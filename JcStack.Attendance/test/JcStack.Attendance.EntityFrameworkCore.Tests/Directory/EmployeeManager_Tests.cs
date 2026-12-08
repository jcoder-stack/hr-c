using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Shouldly;
using Volo.Abp;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EmployeeManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly EmployeeManager _manager;
    private readonly IEmployeeRepository _repository;

    public EmployeeManager_Tests()
    {
        _manager = GetRequiredService<EmployeeManager>();
        _repository = GetRequiredService<IEmployeeRepository>();
    }

    [Fact]
    public async Task Should_Throw_When_External_Id_Used_By_Other_Employee()
    {
        var employee = await _manager.CreateAsync(null, "赵六");
        var ex = await Should.ThrowAsync<BusinessException>(() =>
            _manager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, AttendanceTestData.EmployeeAWeComId));
        ex.Code.ShouldBe(AttendanceErrorCodes.EmployeeExternalIdAlreadyExists);
    }

    [Fact]
    public async Task Spaces_Around_An_Account_Do_Not_Make_It_Another_Account()
    {
        var employee = await _manager.CreateAsync(null, "孙八");
        var ex = await Should.ThrowAsync<BusinessException>(() =>
            _manager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, $"{AttendanceTestData.EmployeeAWeComId} "));
        ex.Code.ShouldBe(AttendanceErrorCodes.EmployeeExternalIdAlreadyExists);

        await _manager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, " sunba ");
        employee.FindExternalId(ExternalIdProvider.WeCom).ShouldBe("sunba");
    }

    [Fact]
    public async Task Resaving_The_Same_Account_Keeps_The_Binding_And_A_Different_Account_Is_Manual()
    {
        var employee = await _manager.CreateAsync(null, "钱七");
        await _manager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, "qianqi", ExternalIdBindingSource.AutoByName, "钱七");

        // 普通保存把未改动的账号原样传回来，不应该把自动匹配的绑定改写成本次的 Manual
        await _manager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, "qianqi");
        var kept = employee.ExternalIds.Single(x => x.Provider == ExternalIdProvider.WeCom);
        kept.BindingSource.ShouldBe(ExternalIdBindingSource.AutoByName);
        kept.MatchedName.ShouldBe("钱七");

        await _manager.SetExternalIdAsync(employee, ExternalIdProvider.WeCom, "qianqi-new");
        var changed = employee.ExternalIds.Single(x => x.Provider == ExternalIdProvider.WeCom);
        changed.Value.ShouldBe("qianqi-new");
        changed.BindingSource.ShouldBe(ExternalIdBindingSource.Manual);
        changed.BoundAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Creating_An_Employee_With_An_Existing_Name_Is_Rejected_Even_If_That_One_Left_But_Not_If_Deleted()
    {
        var leaver = new Employee(Guid.NewGuid(), null, "重名甲").CorrectHireDate(new DateOnly(2024, 1, 1)).Terminate(new DateOnly(2024, 6, 30));
        var gone = new Employee(Guid.NewGuid(), null, "重名乙");
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(leaver, autoSave: true);
            await _repository.InsertAsync(gone, autoSave: true);
        });
        await WithUnitOfWorkAsync(() => _repository.DeleteAsync(gone.Id, autoSave: true));

        var ex = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _manager.CreateAsync(null, "重名甲")));
        ex.Code.ShouldBe(AttendanceErrorCodes.EmployeeNameDuplicate);
        (await WithUnitOfWorkAsync(() => _manager.CreateAsync(null, "重名乙"))).Name.ShouldBe("重名乙");
    }
}
