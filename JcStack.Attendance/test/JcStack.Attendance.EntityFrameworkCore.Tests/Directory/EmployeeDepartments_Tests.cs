using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.MultiTenancy;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EmployeeDepartments_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeRepository _repository;

    public EmployeeDepartments_Tests()
    {
        _repository = GetRequiredService<IEmployeeRepository>();
    }

    [Fact]
    public async Task Departments_Survive_A_Round_Trip_Even_Without_IncludeDetails()
    {
        var employeeId = Guid.NewGuid();
        Guid a = AttendanceTestData.DepartmentChildId, b = AttendanceTestData.DepartmentRootId;

        await WithUnitOfWorkAsync(async () =>
        {
            var employee = new Employee(employeeId, null, "多部门员工");
            employee.SetDepartments(new[] { (b, "研发中心"), (a, "平台组") }, Guid.NewGuid);
            await _repository.InsertAsync(employee, autoSave: true);
        });

        var byGet = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        byGet.DepartmentIdsInOrder().ShouldBe(new[] { b, a });

        var byList = await WithUnitOfWorkAsync(() => _repository.GetListByIdsAsync(new[] { employeeId }, includeDetails: false));
        byList.ShouldHaveSingleItem().DepartmentIdsInOrder().ShouldBe(new[] { b, a });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Changing_A_Detached_Employee_Replaces_Its_Child_Rows(bool keepOne, bool viaUpdateMany)
    {
        var employeeId = Guid.NewGuid();
        Guid a = AttendanceTestData.DepartmentChildId, b = AttendanceTestData.DepartmentRootId, c = Guid.NewGuid();

        await WithUnitOfWorkAsync(async () =>
        {
            var employee = new Employee(employeeId, null, "调岗员工");
            employee.SetDepartments(new[] { (a, "平台组"), (b, "研发中心") }, Guid.NewGuid);
            employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "old-account");
            await _repository.InsertAsync(employee, autoSave: true);
        });

        // 读与写分属两个工作单元，写入时实体已脱离读取它的 DbContext
        var detached = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        var expected = keepOne ? new[] { b } : new[] { c, a };
        detached.SetDepartments(expected.Select(id => (id, "部门")).ToList(), Guid.NewGuid);
        detached.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "new-account");
        await WithUnitOfWorkAsync(() => viaUpdateMany
            ? _repository.UpdateManyAsync(new[] { detached })
            : _repository.UpdateAsync(detached));

        detached.DepartmentIdsInOrder().ShouldBe(expected);
        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        reloaded.DepartmentIdsInOrder().ShouldBe(expected);
        reloaded.ExternalIds.ShouldHaveSingleItem().Value.ShouldBe("new-account");
        (await WithUnitOfWorkAsync(() => _repository.FindByExternalIdAsync(ExternalIdProvider.WeCom, "old-account"))).ShouldBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Detached_Employee_Loaded_Without_Details_Keeps_Its_Child_Rows(bool viaUpdateMany)
    {
        var employeeId = await SeedAsync(AttendanceTestData.DepartmentChildId, AttendanceTestData.DepartmentRootId);

        // 外部账号未加载（null）时不能按「全移走了」处理
        var detached = await WithUnitOfWorkAsync(() => viaUpdateMany
            ? _repository.GetListByIdsAsync(new[] { employeeId }).ContinueWith(t => t.Result.Single())
            : _repository.GetAsync(employeeId, includeDetails: false));
        detached.SetTitle("组长");
        await WithUnitOfWorkAsync(() => viaUpdateMany ? _repository.UpdateManyAsync(new[] { detached }) : _repository.UpdateAsync(detached));

        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        reloaded.Title.ShouldBe("组长");
        reloaded.DepartmentIdsInOrder().ShouldBe(new[] { AttendanceTestData.DepartmentChildId, AttendanceTestData.DepartmentRootId });
        reloaded.ExternalIds.ShouldHaveSingleItem().Value.ShouldBe(AccountOf(employeeId));
    }

    [Fact]
    public async Task A_Detached_Update_Leaves_No_Removed_Rows_In_The_Aggregate_Before_Saving()
    {
        var employeeId = await SeedAsync(AttendanceTestData.DepartmentChildId, AttendanceTestData.DepartmentRootId);
        var detached = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        var moved = Guid.NewGuid();
        detached.SetDepartments(new[] { (moved, "新部门") }, Guid.NewGuid);

        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.UpdateAsync(detached);
            detached.DepartmentIdsInOrder().ShouldBe(new[] { moved });
        });
    }

    [Fact]
    public async Task Reordering_A_Detached_Employee_Keeps_The_Rows_And_Saves_The_New_Order()
    {
        Guid a = AttendanceTestData.DepartmentChildId, b = AttendanceTestData.DepartmentRootId;
        var employeeId = await SeedAsync(a, b);
        var detached = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        var rowIds = detached.Departments.Select(d => d.Id).OrderBy(x => x).ToList();

        detached.SetDepartments(new[] { (b, "研发中心"), (a, "平台组") }, Guid.NewGuid);
        await WithUnitOfWorkAsync(() => _repository.UpdateAsync(detached));

        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        reloaded.DepartmentIdsInOrder().ShouldBe(new[] { b, a });
        reloaded.Departments.Select(d => d.Id).OrderBy(x => x).ShouldBe(rowIds);
    }

    [Fact]
    public async Task A_Stale_Detached_Employee_Cannot_Bring_Back_Departments_Changed_Meanwhile()
    {
        Guid a = AttendanceTestData.DepartmentChildId, b = AttendanceTestData.DepartmentRootId, c = Guid.NewGuid();
        var employeeId = await SeedAsync(a, b);
        var stale = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));

        // 别人只动了第二个部门：DepartmentId 等标量都没变，靠子集合变化刷新并发戳
        await WithUnitOfWorkAsync(async () =>
        {
            var fresh = await _repository.GetAsync(employeeId);
            fresh.SetDepartments(new[] { (a, "平台组"), (c, "新部门") }, Guid.NewGuid);
            await _repository.UpdateAsync(fresh);
        });

        stale.SetTitle("组长");
        // 测试库关了事务，被拒的 SaveChanges 不会回滚已执行的语句，这里只断言被拒；生产库 SaveChanges 自带事务
        await Should.ThrowAsync<AbpDbConcurrencyException>(() => WithUnitOfWorkAsync(() => _repository.UpdateAsync(stale)));
    }

    [Fact]
    public async Task A_Detached_Employee_Saved_Under_Another_Tenant_Still_Replaces_Its_Rows()
    {
        var currentTenant = GetRequiredService<ICurrentTenant>();
        var employeeId = Guid.NewGuid();
        Guid a = AttendanceTestData.DepartmentChildId, b = AttendanceTestData.DepartmentRootId;
        Employee detached;
        using (currentTenant.Change(AttendanceTestData.TenantId))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var employee = new Employee(employeeId, AttendanceTestData.TenantId, "租户员工");
                employee.SetDepartments(new[] { (a, "平台组") }, Guid.NewGuid);
                await _repository.InsertAsync(employee, autoSave: true);
            });
            detached = await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId));
        }

        detached.SetDepartments(new[] { (b, "研发中心") }, Guid.NewGuid);
        await WithUnitOfWorkAsync(() => _repository.UpdateAsync(detached));

        using (currentTenant.Change(AttendanceTestData.TenantId))
            (await WithUnitOfWorkAsync(() => _repository.GetAsync(employeeId))).DepartmentIdsInOrder().ShouldBe(new[] { b });
    }

    private static string AccountOf(Guid employeeId) => "account-" + employeeId.ToString("N");

    private async Task<Guid> SeedAsync(params Guid[] departmentIds)
    {
        var employeeId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var employee = new Employee(employeeId, null, "员工");
            employee.SetDepartments(departmentIds.Select(id => (id, "部门")).ToList(), Guid.NewGuid);
            employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, AccountOf(employeeId));
            await _repository.InsertAsync(employee, autoSave: true);
        });
        return employeeId;
    }
}
