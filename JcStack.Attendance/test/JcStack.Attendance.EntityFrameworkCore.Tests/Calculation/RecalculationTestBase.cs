using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Calculation;

/// <summary>重算与异常清单测试共用的造数：不带 [Fact]，子类不会把基类用例再跑一遍。</summary>
public abstract class RecalculationTestBase : AttendanceEntityFrameworkCoreTestBase
{
    protected async Task<Guid> SeedGroupAsync(Guid employeeId, int makeupDeadlineHours = 72, string groupName = "G", DateOnly? effectiveDate = null, DateOnly? expiryDate = null)
    {
        var shifts = GetRequiredService<IShiftAppService>(); var groups = GetRequiredService<IAttendanceGroupAppService>(); var assignments = GetRequiredService<IEmployeeAssignmentAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto { Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "S", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5) });
        Guid? s = shift.Id;
        var group = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = groupName, MakeupDeadlineHours = makeupDeadlineHours,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = s, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        await assignments.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = employeeId, AttendanceGroupId = group.Id, EffectiveDate = effectiveDate ?? new DateOnly(2026, 1, 1), ExpiryDate = expiryDate });
        return group.Id;
    }
}
