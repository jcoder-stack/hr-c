using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Schedule;

/// <summary>按打卡匹配班次测试共用的造数：不带 [Fact]，子类不会把基类用例再跑一遍。</summary>
public abstract class ShiftMatchTestBase : RecalculationTestBase
{
    protected static readonly Guid Emp = AttendanceTestData.EmployeeAId;
    // 2026-01-05 周一 … 01-09 周五；01-12 是第二周周一
    protected static readonly DateOnly Mon = new(2026, 1, 5), Fri = new(2026, 1, 9), NextMon = new(2026, 1, 12);
    protected static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    protected IEmployeeDayScheduleRepository Schedules => GetRequiredService<IEmployeeDayScheduleRepository>();

    protected async Task<(Guid Day, Guid Night)> SeedShiftsAsync()
    {
        var shifts = GetRequiredService<IShiftAppService>();
        var day = await shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = "D4", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = new TimeSpan(11, 40, 0) }, new() { Index = 1, Start = new TimeSpan(13, 10, 0), End = new TimeSpan(17, 30, 0) } }
        });
        var night = await shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = "N", Name = "晚班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(20), End = TimeSpan.FromHours(26) }, new() { Index = 1, Start = TimeSpan.FromHours(28), End = TimeSpan.FromHours(32) } }
        });
        return (day.Id, night.Id);
    }

    /// <summary>白班时段 4:00 到 <paramref name="dayWindowEnd"/>，晚班时段从那里接到次日 4:00。</summary>
    protected static CreateUpdateAttendanceGroupDto MatchGroupInput(Guid day, Guid night, TimeSpan dayWindowEnd, string? code = null) => new()
    {
        Code = code ?? "G-" + Guid.NewGuid().ToString("N")[..6], Name = "一线",
        WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = day, RestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday } },
        ShiftMatch = new ShiftMatchDto
        {
            Candidates =
            {
                new() { ShiftId = day, WindowStart = TimeSpan.FromHours(4), WindowEnd = dayWindowEnd },
                new() { ShiftId = night, WindowStart = dayWindowEnd, WindowEnd = TimeSpan.FromHours(28) }
            }
        },
        OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
    };

    protected async Task<Guid> SeedMatchGroupAsync(Guid day, Guid night, DateOnly? effectiveDate = null, DateOnly? expiryDate = null)
    {
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(MatchGroupInput(day, night, TimeSpan.FromHours(14)));
        await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = Emp, AttendanceGroupId = group.Id, EffectiveDate = effectiveDate ?? new DateOnly(2026, 1, 1), ExpiryDate = expiryDate });
        return group.Id;
    }

    protected Task InsertPunchesAsync(params (DateOnly Date, int DayOffset, int H, int M, PunchType Side)[] punches)
        => WithUnitOfWorkAsync(async () =>
        {
            var repo = GetRequiredService<IPunchRecordRepository>();
            foreach (var (date, offset, h, m, side) in punches)
            {
                var utc = LocalTime.ToUtc(date.AddDays(offset).ToDateTime(new TimeOnly(h, m)), Tz);
                var punch = new PunchRecord(Guid.NewGuid(), null, Emp, utc, PunchSource.WeCom, PunchKind.Normal, $"{Emp:N}|{utc:O}", null, null);
                punch.SetWeComMarks(side, WeComPunchMark.None);
                await repo.InsertAsync(punch);
            }
        });

    protected static (DateOnly, int, int, int, PunchType)[] DayPunches(DateOnly d) => new[]
    {
        (d, 0, 7, 55, PunchType.CheckIn), (d, 0, 11, 42, PunchType.CheckOut), (d, 0, 13, 5, PunchType.CheckIn), (d, 0, 17, 35, PunchType.CheckOut)
    };

    protected static (DateOnly, int, int, int, PunchType)[] NightPunches(DateOnly d) => new[]
    {
        (d, 0, 19, 50, PunchType.CheckIn), (d, 1, 2, 5, PunchType.CheckOut), (d, 1, 3, 55, PunchType.CheckIn), (d, 1, 8, 5, PunchType.CheckOut)
    };

    protected Task RecalculateAsync(DateOnly from, DateOnly to)
        => WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(from, to, new[] { Emp }));

    protected async Task<Dictionary<DateOnly, EmployeeDaySchedule>> RowsAsync(DateOnly from, DateOnly to)
        => (await WithUnitOfWorkAsync(() => Schedules.GetListAsync(Emp, from, to))).ToDictionary(s => s.Date);
}
