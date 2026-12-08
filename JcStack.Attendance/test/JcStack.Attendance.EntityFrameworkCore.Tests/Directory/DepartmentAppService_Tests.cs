using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Schedule;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Guids;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class DepartmentAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IDepartmentAppService _service;
    private readonly IDepartmentRepository _departments;
    private readonly IAssignmentRuleRepository _rules;
    private readonly IGuidGenerator _guidGenerator;

    public DepartmentAppService_Tests()
    {
        _service = GetRequiredService<IDepartmentAppService>();
        _departments = GetRequiredService<IDepartmentRepository>();
        _rules = GetRequiredService<IAssignmentRuleRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    private Task<Department> SeedAsync(string name, Guid? parentId = null, string? code = null)
        => WithUnitOfWorkAsync(async () =>
        {
            var department = new Department(_guidGenerator.Create(), name, parentId, code);
            await _departments.InsertAsync(department, autoSave: true);
            return department;
        });

    [Fact]
    public async Task Keyword_Matches_Name_Or_Code()
    {
        await SeedAsync("财务部", code: "FIN");

        (await _service.GetListAsync(new GetDepartmentListInput { Filter = "平台" })).Items
            .ShouldHaveSingleItem().Name.ShouldBe("平台组");
        (await _service.GetListAsync(new GetDepartmentListInput { Filter = "FIN" })).Items
            .ShouldHaveSingleItem().Name.ShouldBe("财务部");
        // 不带关键字时两条都在——只断言包含，不数总数，免得种子数据增减时误伤这条与关键字无关的用例
        (await _service.GetListAsync(new GetDepartmentListInput())).Items.Select(d => d.Name).ShouldContain("财务部");
    }

    [Fact]
    public async Task Update_Changes_Only_The_Code()
    {
        var department = await SeedAsync("有编码的部");

        var dto = await _service.UpdateAsync(department.Id, new UpdateDepartmentDto { Code = "NEW" });

        dto.Code.ShouldBe("NEW");
        dto.Name.ShouldBe("有编码的部");
    }

    [Fact]
    public async Task Delete_Is_Refused_While_Employees_Sub_Departments_Or_Rules_Still_Use_The_Department()
    {
        // 部门是软删，删完员工的 DepartmentId 还指着这一行，月报与异常清单的部门名会变空；规则指着不存在的部门就再也展开不出分配
        var withEmployees = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(AttendanceTestData.DepartmentChildId));
        withEmployees.Code.ShouldBe(AttendanceErrorCodes.DepartmentInUse);
        withEmployees.Data["EmployeeCount"].ShouldBe(1L);

        var parent = await SeedAsync("有子部门的部");
        await SeedAsync("子部", parentId: parent.Id);
        var withChildren = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(parent.Id));
        withChildren.Code.ShouldBe(AttendanceErrorCodes.DepartmentInUse);
        withChildren.Data["ChildCount"].ShouldBe(1);

        var ruled = await SeedAsync("被规则指着的部");
        await _rules.InsertAsync(AssignmentRule.ForDepartment(_guidGenerator.Create(), null, Guid.NewGuid(), ruled.Id, false, new DateOnly(2020, 1, 1), null, priority: 0), autoSave: true);
        var withRules = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(ruled.Id));
        withRules.Code.ShouldBe(AttendanceErrorCodes.DepartmentInUse);
        withRules.Data["RuleCount"].ShouldBe(1);

        var empty = await SeedAsync("空部门");
        await _service.DeleteAsync(empty.Id);
        (await _service.GetListAsync(new GetDepartmentListInput())).Items.ShouldNotContain(d => d.Id == empty.Id);
    }
}
