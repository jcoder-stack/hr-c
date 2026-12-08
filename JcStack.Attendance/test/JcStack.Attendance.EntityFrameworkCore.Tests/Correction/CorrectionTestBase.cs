using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Correction;

/// <summary>纠正相关用例共用的夹具：一个固定班考勤组 + 一段排班。测试时钟固定在 2026-01-15，用例统一落在 2025-12。</summary>
public abstract class CorrectionTestBase : AttendanceEntityFrameworkCoreTestBase
{
    protected static readonly DateOnly PeriodFrom = new(2025, 12, 1);
    protected static readonly DateOnly PeriodTo = new(2025, 12, 31);

    protected async Task SeedGroupAsync(Guid employeeId, bool overtimeEnabled = false)
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "S", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5),
            OvertimeStartTime = overtimeEnabled ? TimeSpan.FromHours(18) : null
        });
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = "G", MakeupDeadlineHours = 72, OvertimeEnabled = overtimeEnabled,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = employeeId, AttendanceGroupId = group.Id, EffectiveDate = PeriodFrom });
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { employeeId }, From = PeriodFrom, To = PeriodTo });
    }

    /// <summary>UTC = 本地 − 8h（Asia/Shanghai）。</summary>
    protected static DateTime Utc(DateOnly date, string localTime)
    {
        var parts = localTime.Split(':');
        return date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(int.Parse(parts[0]) * 60 + int.Parse(parts[1]) - 8 * 60);
    }

    protected async Task<PunchRecord> PunchAsync(Guid employeeId, DateOnly date, string localTime)
    {
        var punches = GetRequiredService<IPunchRecordRepository>();
        var punch = new PunchRecord(Guid.NewGuid(), null, employeeId, Utc(date, localTime), PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date:yyyy-MM-dd}|{localTime}", null, null);
        return await WithUnitOfWorkAsync(() => punches.InsertAsync(punch));
    }
}
