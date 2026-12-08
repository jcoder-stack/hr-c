using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.Guids;
using Xunit;

namespace JcStack.Attendance.Directory;

/// <summary>DepartmentName 不再是 Employee 的标量属性，按它排序要落到「排在最前的部门」（Order == 0）名字上。</summary>
public class EmployeeRepository_Sorting_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IGuidGenerator _guidGenerator;

    public EmployeeRepository_Sorting_Tests()
    {
        _employees = GetRequiredService<IEmployeeRepository>();
        _departments = GetRequiredService<IDepartmentRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    private async Task<(Guid None, Guid A, Guid B)> GivenThreeEmployeesWithDistinctFirstDepartmentsAsync()
    {
        var departmentA = Guid.NewGuid();
        var departmentB = Guid.NewGuid();

        var none = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        await WithUnitOfWorkAsync(async () =>
        {
            await _departments.InsertAsync(new Department(departmentA, "A"), autoSave: true);
            await _departments.InsertAsync(new Department(departmentB, "B"), autoSave: true);

            var employeeNone = new Employee(none, null, "SortEmpNone");
            await _employees.InsertAsync(employeeNone, autoSave: true);

            var employeeA = new Employee(a, null, "SortEmpA");
            employeeA.SetDepartments(new[] { (departmentA, "A") }, _guidGenerator.Create);
            await _employees.InsertAsync(employeeA, autoSave: true);

            var employeeB = new Employee(b, null, "SortEmpB");
            employeeB.SetDepartments(new[] { (departmentB, "B") }, _guidGenerator.Create);
            await _employees.InsertAsync(employeeB, autoSave: true);
        });

        return (none, a, b);
    }

    [Fact]
    public async Task GetPagedListAsync_Sorts_By_First_Department_Name_With_No_Department_First_And_Last_Descending()
    {
        var (none, a, b) = await GivenThreeEmployeesWithDistinctFirstDepartmentsAsync();

        (await _employees.GetPagedListAsync("SortEmp", null, null, 0, 50, "departmentName"))
            .Select(e => e.Id).ShouldBe(new[] { none, a, b });
        (await _employees.GetPagedListAsync("SortEmp", null, null, 0, 50, "departmentName desc"))
            .Select(e => e.Id).ShouldBe(new[] { b, a, none });
    }
}
