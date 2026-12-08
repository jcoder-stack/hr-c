using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace JcStack.Attendance.Directory;

public class EmployeeEmployments_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeRepository _employees;

    public EmployeeEmployments_Tests() => _employees = GetRequiredService<IEmployeeRepository>();

    [Fact]
    public async Task Spans_Changed_On_A_Detached_Employee_Round_Trip_And_Load_Without_Asking_For_Details()
    {
        var e = new Employee(Guid.NewGuid(), null, "段一").CorrectHireDate(new DateOnly(2025, 1, 1));
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        var detached = await WithUnitOfWorkAsync(() => _employees.GetAsync(e.Id));
        detached.Terminate(new DateOnly(2026, 9, 5)).Rehire(new DateOnly(2026, 9, 15));
        await WithUnitOfWorkAsync(() => _employees.UpdateAsync(detached, autoSave: true));

        var byIds = await WithUnitOfWorkAsync(() => _employees.GetListByIdsAsync(new[] { e.Id }, includeDetails: false));
        var single = await WithUnitOfWorkAsync(() => _employees.GetAsync(e.Id, includeDetails: false));

        foreach (var loaded in new[] { byIds.Single(), single })
        {
            loaded.Employments.Select(s => (s.HireDate, s.LeaveDate)).ShouldBe(new (DateOnly?, DateOnly?)[]
            {
                (new DateOnly(2025, 1, 1), new DateOnly(2026, 9, 5)),
                (new DateOnly(2026, 9, 15), null)
            });
            loaded.IsActiveOn(new DateOnly(2026, 9, 10)).ShouldBeFalse();
        }
    }

    // 迁移回填 SQL 手写了 JSON 的键名与日期格式，必须与 EF 读写的一致
    [Fact]
    public async Task The_Json_Shape_Written_By_The_Migration_Backfill_Is_Readable()
    {
        var e = new Employee(Guid.NewGuid(), null, "段四").CorrectHireDate(new DateOnly(2025, 1, 1)).Terminate(new DateOnly(2026, 9, 5));
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        await WithUnitOfWorkAsync(async () =>
        {
            var db = (DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync();
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"" + AttendanceDbProperties.DbTablePrefix + "Employees\" SET \"Employments\" = {0} WHERE \"Id\" = {1}",
                "[{\"HireDate\":\"2024-03-01\",\"LeaveDate\":null}]", e.Id);
        });

        var loaded = await WithUnitOfWorkAsync(() => _employees.GetAsync(e.Id));

        loaded.Employments.Select(s => (s.HireDate, s.LeaveDate)).ShouldBe(new (DateOnly?, DateOnly?)[] { (new DateOnly(2024, 3, 1), null) });
    }
}
