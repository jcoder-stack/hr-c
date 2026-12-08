using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.Guids;
using Xunit;

namespace JcStack.Attendance.Directory;

/// <summary>员工可归属多个部门后，按部门查人要看「任一部门命中」，不能只看并存期镜像的第一个部门。</summary>
public class EmployeeRepository_DepartmentFilter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IEmployeeTagAppService _tags;
    private readonly EmployeeTagMemberResolver _resolver;
    private readonly IGuidGenerator _guidGenerator;

    public EmployeeRepository_DepartmentFilter_Tests()
    {
        _employees = GetRequiredService<IEmployeeRepository>();
        _departments = GetRequiredService<IDepartmentRepository>();
        _tags = GetRequiredService<IEmployeeTagAppService>();
        _resolver = GetRequiredService<EmployeeTagMemberResolver>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    private async Task<(Guid A, Guid B, Guid C, Guid P, Guid Q, Guid R)> GivenScenarioAsync()
    {
        Guid a = AttendanceTestData.DepartmentRootId, b = AttendanceTestData.DepartmentChildId;
        var c = Guid.NewGuid();
        var p = Guid.NewGuid();
        var q = Guid.NewGuid();
        var r = Guid.NewGuid();

        await WithUnitOfWorkAsync(async () =>
        {
            await _departments.InsertAsync(new Department(c, "丙部门"), autoSave: true);

            var pEmployee = new Employee(p, null, "员工P");
            pEmployee.SetDepartments(new[] { (a, "甲部门"), (b, "乙部门") }, Guid.NewGuid);
            await _employees.InsertAsync(pEmployee, autoSave: true);

            var qEmployee = new Employee(q, null, "员工Q");
            qEmployee.SetDepartments(new[] { (b, "乙部门") }, Guid.NewGuid);
            await _employees.InsertAsync(qEmployee, autoSave: true);

            var rEmployee = new Employee(r, null, "员工R");
            rEmployee.SetDepartments(new[] { (c, "丙部门") }, Guid.NewGuid);
            await _employees.InsertAsync(rEmployee, autoSave: true);
        });

        return (a, b, c, p, q, r);
    }

    // 种子数据里企微员工 A 挂在乙部门、员工 B 挂在甲部门，断言用相对量（是否含 P/Q/R）而不是精确集合，
    // 否则会把种子员工也算作失败原因。

    [Fact]
    public async Task List_Count_And_Page_By_Department_Should_Match_Any_Of_The_Employees_Departments()
    {
        var before = await _employees.GetCountAsync(null, AttendanceTestData.DepartmentChildId, null);
        var (a, b, _, p, q, r) = await GivenScenarioAsync();

        var byA = (await _employees.GetListByDepartmentIdsAsync(new[] { a })).Select(e => e.Id).ToList();
        var byB = (await _employees.GetListByDepartmentIdsAsync(new[] { b })).Select(e => e.Id).ToList();
        var byAB = (await _employees.GetListByDepartmentIdsAsync(new[] { a, b })).Select(e => e.Id).ToList();

        byA.ShouldContain(p);
        byA.ShouldNotContain(q);
        byA.ShouldNotContain(r);
        byB.ShouldContain(p);
        byB.ShouldContain(q);
        byB.ShouldNotContain(r);
        byAB.ShouldContain(p);
        byAB.ShouldContain(q);
        byAB.Distinct().Count().ShouldBe(byAB.Count);

        // 乙部门新增 P、Q 两人，计数应恰好多 2
        (await _employees.GetCountAsync(null, b, null) - before).ShouldBe(2);
        var page = (await _employees.GetPagedListAsync(null, b, null, 0, 50, null)).Select(e => e.Id).ToList();
        page.ShouldContain(p);
        page.ShouldContain(q);
        page.ShouldNotContain(r);
    }

    [Fact]
    public async Task Tag_Department_Member_Should_Resolve_Every_Employee_In_That_Department()
    {
        var (_, b, _, p, q, r) = await GivenScenarioAsync();

        var tag = await _tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "乙部门标签", IsActive = true });
        await _tags.AddDepartmentAsync(tag.Id, new AddTagDepartmentDto { DepartmentId = b, IncludeSubDepartments = false });

        var resolved = await _resolver.ResolveAsync(tag.Id);

        resolved.Select(e => e.Id).ShouldContain(p);
        resolved.Select(e => e.Id).ShouldContain(q);
        resolved.Select(e => e.Id).ShouldNotContain(r);
    }
}
