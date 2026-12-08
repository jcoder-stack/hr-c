using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class EmployeeDirectorySync_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly EmployeeDirectorySync _sync;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;

    public EmployeeDirectorySync_Tests()
    {
        _sync = GetRequiredService<EmployeeDirectorySync>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _departments = GetRequiredService<IDepartmentRepository>();
    }

    [Fact]
    public async Task Lookup_Never_Creates_Employees_Or_Departments()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var employeesBefore = (await WithUnitOfWorkAsync(() => _employees.GetListAsync())).Count;
        var departmentsBefore = (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).Count;

        var result = await WithUnitOfWorkAsync(() => _sync.LookupAsync(new[]
        {
            new DirectoryEntry("u001", "考勤组2", "08:00-17:30"),
            new DirectoryEntry("u404", null, null)
        }, dryRun: false));

        result.EmployeeIdsByAccount.Keys.ShouldBe(new[] { "u001" });
        result.UnknownAccounts.ShouldBe(new[] { "u404" });
        (await WithUnitOfWorkAsync(() => _employees.GetListAsync())).Count.ShouldBe(employeesBefore);
        (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).Count.ShouldBe(departmentsBefore);
    }

    [Fact]
    public async Task Lookup_Updates_External_Snapshot_For_An_Existing_Employee_Except_On_A_Dry_Run()
    {
        await WithUnitOfWorkAsync(() => _sync.LookupAsync(new[]
        {
            new DirectoryEntry(AttendanceTestData.EmployeeAWeComId, "干跑组", null)
        }, dryRun: true));
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(AttendanceTestData.EmployeeAId))).ExternalGroupName.ShouldNotBe("干跑组");

        var result = await WithUnitOfWorkAsync(() => _sync.LookupAsync(new[]
        {
            new DirectoryEntry(AttendanceTestData.EmployeeAWeComId, "大小周考勤", null)
        }, dryRun: false));

        result.EmployeeIdsByAccount[AttendanceTestData.EmployeeAWeComId].ShouldBe(AttendanceTestData.EmployeeAId);
        var a = await WithUnitOfWorkAsync(() => _employees.GetAsync(AttendanceTestData.EmployeeAId));
        a.ExternalGroupName.ShouldBe("大小周考勤");
    }
}
