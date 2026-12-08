using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

public class DepartmentPathResolver_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly DepartmentPathResolver _resolver;
    private readonly IDepartmentRepository _departments;

    public DepartmentPathResolver_Tests()
    {
        _resolver = GetRequiredService<DepartmentPathResolver>();
        _departments = GetRequiredService<IDepartmentRepository>();
    }

    [Fact]
    public async Task Should_Hang_An_Existing_Root_Under_The_Company_Only_On_Save_And_Create_Nothing_The_Second_Time()
    {
        var legacyRoot = new Department(Guid.NewGuid(), "中心A");
        await WithUnitOfWorkAsync(() => _departments.InsertAsync(legacyRoot, autoSave: true));

        await WithUnitOfWorkAsync(async () =>
        {
            var s = await _resolver.BeginAsync();
            s.Resolve(DepartmentPathResolver.Split("X公司/中心A/部门B"))!.Name.ShouldBe("部门B");
        });
        (await WithUnitOfWorkAsync(() => _departments.GetAsync(legacyRoot.Id))).ParentId.ShouldBeNull();

        var leaf = await WithUnitOfWorkAsync(async () =>
        {
            var session = await _resolver.BeginAsync();
            var d = session.Resolve(DepartmentPathResolver.Split("X公司/中心A/部门B"));
            session.Reparented.ShouldHaveSingleItem().Id.ShouldBe(legacyRoot.Id);
            session.Created.Select(c => c.Name).ShouldBe(new[] { "X公司", "部门B" }, ignoreOrder: true);
            await session.SaveAsync();
            return d!;
        });

        var all = await WithUnitOfWorkAsync(() => _departments.GetListAsync());
        var company = all.Single(d => d.Name == "X公司");
        company.ParentId.ShouldBeNull();
        all.Single(d => d.Id == legacyRoot.Id).ParentId.ShouldBe(company.Id);
        leaf.ParentId.ShouldBe(legacyRoot.Id);

        await WithUnitOfWorkAsync(async () =>
        {
            var s = await _resolver.BeginAsync();
            s.Resolve(DepartmentPathResolver.Split("X公司/中心A/部门B"))!.Name.ShouldBe("部门B");
            s.Created.ShouldBeEmpty();
            s.Reparented.ShouldBeEmpty();
        });
    }
}
