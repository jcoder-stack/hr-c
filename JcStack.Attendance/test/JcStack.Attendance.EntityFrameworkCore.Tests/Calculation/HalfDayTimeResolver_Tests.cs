using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class HalfDayTimeResolver_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private readonly HalfDayTimeResolver _resolver;
    private readonly IShiftRepository _shifts;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceDayRepository _days;
    private readonly IRequestPolicyRepository _policies;

    public HalfDayTimeResolver_Tests()
    {
        _resolver = GetRequiredService<HalfDayTimeResolver>();
        _shifts = GetRequiredService<IShiftRepository>();
        _schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
        _days = GetRequiredService<IAttendanceDayRepository>();
        _policies = GetRequiredService<IRequestPolicyRepository>();
    }

    private static DateOnly D(int day) => new(2026, 1, day);
    private static DateTime L(int day, string hhmm) => D(day).ToDateTime(TimeOnly.Parse(hhmm), DateTimeKind.Utc).AddHours(-8);

    private async Task<Guid> SeedAsync(Shift? shift, params (int Day, DayKind Kind)[] days)
    {
        var employeeId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            if (shift != null) await _shifts.InsertAsync(shift);
            foreach (var (day, kind) in days)
            {
                var workShift = kind == DayKind.ScheduledWorkday ? shift : null;
                var (ws, we) = ScheduleGenerator.Window(D(day), workShift, Tz, 4);
                await _schedules.InsertAsync(new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, D(day),
                    new ScheduleDecision(kind, Guid.NewGuid(), workShift?.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, ws, we)));
            }
        });
        return employeeId;
    }

    private Task SetTripDeductsLunchAsync(bool deductLunch) => WithUnitOfWorkAsync(async () =>
    {
        var policy = await _policies.FindAsync(RequestKind.BusinessTrip, null);
        if (policy == null) await _policies.InsertAsync(new RequestPolicy(Guid.NewGuid(), null, RequestKind.BusinessTrip, null, LeaveDurationBasis.ScheduledWorkdays, 0, 0, RoundingMode.Up, deductLunch));
        else await _policies.UpdateAsync(policy.SetRules(policy.DurationBasis, policy.MinimumMinutes, policy.RoundingMinutes, policy.RoundingMode, deductLunch));
    });

    private Task<HalfDayTimes> ResolveAsync(Guid employeeId, int from, DayPart startPart, int to, DayPart endPart)
    {
        var span = new HalfDaySpan(Guid.NewGuid(), employeeId, RequestKind.BusinessTrip, null, D(from), D(to), startPart, endPart);
        return WithUnitOfWorkAsync(async () => (await _resolver.ResolveAsync(new[] { span }))[span.RequestId]);
    }

    private static Shift FourPunch() => Shift.CreateFixed(Guid.NewGuid(), null, "FX4-" + Guid.NewGuid().ToString("N")[..6], "FX4",
        new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 50, 0)), new CheckInSegment(1, new TimeSpan(13, 20, 0), new TimeSpan(17, 30, 0)) }, 0, 0);

    [Fact]
    public async Task Flexible_Shift_Halves_Follow_The_Days_Arrival()
    {
        var shift = Shift.CreateFlexible(Guid.NewGuid(), null, "FL-" + Guid.NewGuid().ToString("N")[..6], "FL", 4,
            TimeSpan.FromHours(8), TimeSpan.FromHours(9), 510, TimeSpan.FromHours(12), TimeSpan.FromHours(13), 0, 0);
        var emp = await SeedAsync(shift, (5, DayKind.ScheduledWorkday), (6, DayKind.ScheduledWorkday));
        await SetTripDeductsLunchAsync(true);
        // 1/5 已核算、08:40 进卡：下午跟着到岗收窄到 18:10 下班；1/6 没有日结果，按弹性区间起点到岗
        await WithUnitOfWorkAsync(async () =>
        {
            var day = new AttendanceDay(Guid.NewGuid(), null, emp, D(5));
            var segment = new SegmentOutcome(0, L(5, "08:00"), L(5, "12:00"), L(5, "08:40"), L(5, "12:00"), L(5, "08:40"), L(5, "12:00"), 200, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
            day.Apply(new DayResult(DayFigures.Empty, new[] { segment }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()), 1, DayKind.ScheduledWorkday, null, shift.Id, null, null, DateTime.UtcNow);
            await _days.InsertAsync(day);
        });

        var trip = await ResolveAsync(emp, 5, DayPart.Afternoon, 6, DayPart.Afternoon);
        trip.Days[D(5)].ShouldBe(new UtcInterval(L(5, "13:00"), L(5, "18:10")));
        trip.Days[D(6)].ShouldBe(new UtcInterval(L(6, "08:00"), L(6, "17:30")));
    }

    [Fact]
    public async Task Days_Without_A_Workday_Shift_Are_Left_Unresolved()
    {
        var emp = await SeedAsync(FourPunch(), (9, DayKind.ScheduledWorkday), (10, DayKind.RestDay), (11, DayKind.RestDay));

        // 周五下午出差到周日上午：起点有班次可换算，终点落在休息日，不替它编一个时刻
        var trip = await ResolveAsync(emp, 9, DayPart.Afternoon, 11, DayPart.Morning);
        trip.StartUtc.ShouldBe(L(9, "13:20"));
        trip.EndUtc.ShouldBeNull();
        trip.Days.Keys.ShouldBe(new[] { D(9) });

        // 排班之外的日子同样不换算
        var unscheduled = await ResolveAsync(emp, 12, DayPart.Morning, 12, DayPart.Afternoon);
        unscheduled.StartUtc.ShouldBeNull(); unscheduled.EndUtc.ShouldBeNull(); unscheduled.Days.ShouldBeEmpty();
    }
}
