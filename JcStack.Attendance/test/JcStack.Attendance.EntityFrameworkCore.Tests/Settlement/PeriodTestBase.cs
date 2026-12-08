using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>周期工作台与汇总测试共用的造数：不带 [Fact]，子类不会把基类用例再跑一遍。</summary>
public abstract class PeriodTestBase : AttendanceEntityFrameworkCoreTestBase
{
    protected async Task<Guid> SeedGroupAsync(Guid employeeId, DateOnly effective, bool deleteGroup = false, DateOnly? expiry = null, SettlementMode settlementMode = SettlementMode.System)
    {
        var shifts = GetRequiredService<IShiftAppService>(); var groups = GetRequiredService<IAttendanceGroupAppService>(); var assignments = GetRequiredService<IEmployeeAssignmentAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto { Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "S", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5) });
        Guid? s = shift.Id;
        var group = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = "G", MakeupDeadlineHours = 72, SettlementMode = settlementMode,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = s, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        await assignments.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = employeeId, AttendanceGroupId = group.Id, EffectiveDate = effective, ExpiryDate = expiry });
        // 组没了分配就解析不出组，这个人从此一天也排不出来；应用服务不让删还有在用分配的组，直接走仓储造出这种历史脏数据
        if (deleteGroup) await GetRequiredService<IAttendanceGroupRepository>().DeleteAsync(group.Id, autoSave: true);
        // 分配创建不会自动排班；这里先落一天排班，使 EnsurePeriodsAsync 能在重算前就发现该周期
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { employeeId }, From = effective, To = effective });
        return group.Id;
    }
}
