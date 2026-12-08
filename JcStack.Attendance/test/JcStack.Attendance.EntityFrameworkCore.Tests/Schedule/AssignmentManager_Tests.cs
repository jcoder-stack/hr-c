using System;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class AssignmentManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly AssignmentManager _manager;
    private readonly IEmployeeAssignmentRepository _repo;

    public AssignmentManager_Tests()
    {
        _manager = GetRequiredService<AssignmentManager>();
        _repo = GetRequiredService<IEmployeeAssignmentRepository>();
    }

    [Fact]
    public async Task Manual_Assignments_May_Not_Overlap_Each_Other_But_Rule_Assignments_May_Overlap_Them()
    {
        var manual = await _manager.CreateAsync(null, AttendanceTestData.EmployeeAId, Guid.NewGuid(), new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null);
        await _repo.InsertAsync(manual, autoSave: true);

        var ex = await Should.ThrowAsync<BusinessException>(() =>
            _manager.CreateAsync(null, AttendanceTestData.EmployeeAId, Guid.NewGuid(), new DateOnly(2026, 6, 1), null, AssignmentSource.Manual, null));
        ex.Code.ShouldBe(AttendanceErrorCodes.AssignmentOverlap);

        var byRule = await _manager.CreateAsync(null, AttendanceTestData.EmployeeAId, Guid.NewGuid(), new DateOnly(2026, 1, 1), null, AssignmentSource.DepartmentRule, Guid.NewGuid());
        await _repo.InsertAsync(byRule, autoSave: true);
        (await _repo.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).Count.ShouldBe(2);
    }

}
