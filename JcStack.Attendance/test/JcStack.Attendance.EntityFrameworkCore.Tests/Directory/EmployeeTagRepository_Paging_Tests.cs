using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EmployeeTagRepository_Paging_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeTagRepository _repository;
    public EmployeeTagRepository_Paging_Tests() => _repository = GetRequiredService<IEmployeeTagRepository>();

    private Task SeedAsync(params string[] names)
        => WithUnitOfWorkAsync(() => _repository.InsertManyAsync(
            names.Select(n => new EmployeeTag(Guid.NewGuid(), null, n)).ToList()));

    [Fact]
    public async Task Unknown_Sorting_Falls_Back_To_Name_Instead_Of_Throwing()
    {
        await SeedAsync("b", "a");

        // Dynamic.Core 会原样解析排序字符串，白名单外的表达式不能冒泡成 500
        var rows = await WithUnitOfWorkAsync(() => _repository.GetPagedListAsync(null, false, 0, 10, "Members.Count desc"));

        rows.Select(t => t.Name).ShouldBe(new[] { "a", "b" });
    }

    [Fact]
    public async Task Whitelisted_Sorting_Is_Honoured()
    {
        await SeedAsync("a", "b");
        await WithUnitOfWorkAsync(async () =>
        {
            var a = (await _repository.GetListByKeywordAsync("a")).Single();
            await _repository.UpdateAsync(a.SetActive(false));
        });

        var rows = await WithUnitOfWorkAsync(() => _repository.GetPagedListAsync(null, false, 0, 10, "isActive"));

        rows.Select(t => t.Name).ShouldBe(new[] { "a", "b" });
    }
}
