using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class AssignmentRuleRepository_Paging_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly Guid GroupId = Guid.Parse("55555555-0000-0000-0000-000000000001");
    private static readonly Guid DepartmentId = AttendanceTestData.DepartmentRootId;
    private static readonly Guid TagId = Guid.Parse("66666666-0000-0000-0000-000000000001");
    private static readonly DateOnly From = new(2026, 8, 1);

    private readonly IAssignmentRuleRepository _repository;
    public AssignmentRuleRepository_Paging_Tests() => _repository = GetRequiredService<IAssignmentRuleRepository>();

    private Task SeedAsync(int departmentRules, int tagRules)
    {
        var rules = new List<AssignmentRule>();
        for (var i = 0; i < departmentRules; i++)
            rules.Add(AssignmentRule.ForDepartment(Guid.NewGuid(), null, GroupId, DepartmentId, false, From.AddDays(i), null, priority: 0));
        for (var i = 0; i < tagRules; i++)
            rules.Add(AssignmentRule.ForTag(Guid.NewGuid(), null, GroupId, TagId, From.AddDays(100 + i), null, priority: 0));
        return WithUnitOfWorkAsync(() => _repository.InsertManyAsync(rules));
    }

    [Fact]
    public async Task Keyword_Scope_Takes_The_Union_Of_Departments_And_Tags()
    {
        await SeedAsync(departmentRules: 2, tagRules: 3);

        // 关键字命中的部门与标签各自成一侧，规则要两侧都算进来
        var both = await WithUnitOfWorkAsync(() => _repository.GetCountAsync(new[] { DepartmentId }, new[] { TagId }));
        var tagsOnly = await WithUnitOfWorkAsync(() => _repository.GetCountAsync(Array.Empty<Guid>(), new[] { TagId }));
        var neither = await WithUnitOfWorkAsync(() => _repository.GetCountAsync(Array.Empty<Guid>(), Array.Empty<Guid>()));

        both.ShouldBe(5);
        tagsOnly.ShouldBe(3);
        neither.ShouldBe(0);
    }
}
