using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Calculation;

/// <summary>每一天按当天有效的那一版组规则与班次核算：新版本只管生效日起的日子，重算旧日子结果不变。</summary>
public class AttendanceDayManager_Version_Tests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly DateOnly VersionChange = new(2026, 11, 1);
    private static readonly DateOnly OctoberTuesday = new(2026, 10, 27);
    private static readonly DateOnly NovemberMonday = new(2026, 11, 2);

    private static Shift DayShift()
        => Shift.CreateFixed(Guid.NewGuid(), null, "FX-0800-1700", "白班", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17)) }, 0, 0);

    /// <summary>迟到超 30 分钟按 60 分钟一档向上取整折旷工的组。</summary>
    private static AttendanceGroup LadderGroup(Shift shift)
        => new AttendanceGroup(Guid.NewGuid(), null, "G", "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), Array.Empty<OvertimeRule>())
            .SetAbsenceLadder(30, 60, 30, 60);

    /// <summary>11-01 起换成不折旷工的新一版。</summary>
    private static void DropLadderFromNovember(AttendanceGroup group)
    {
        var old = group.CurrentRules();
        var noLadder = old with { LateAbsenceGraceMinutes = null, LateAbsenceStepMinutes = null, EarlyLeaveAbsenceGraceMinutes = null, EarlyLeaveAbsenceStepMinutes = null };
        group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)> { (null, old), (VersionChange, noLadder) });
    }

    [Theory]
    [InlineData("2026-10-27", 0, 120)]  // v1：迟到 69 分钟超宽限，按小时向上取整折 2 小时旷工
    [InlineData("2026-11-02", 69, 0)]   // v2：阶梯为空，只记迟到
    public async Task Calculate_uses_group_version_of_the_day(string date, int late, int absent)
    {
        var shift = DayShift();
        var group = LadderGroup(shift);
        DropLadderFromNovember(group);
        var day = DateOnly.Parse(date);

        var result = await CalculateLate69Async(day, group, shift);

        (result.Figures.LateMinutes, result.Figures.AbsentMinutes).ShouldBe((late, absent));
    }

    [Fact]
    public async Task Recalculate_old_day_after_new_version_keeps_old_result()
    {
        var shift = DayShift();
        var group = LadderGroup(shift);
        var before = await CalculateLate69Async(OctoberTuesday, group, shift);

        DropLadderFromNovember(group);
        var after = await CalculateLate69Async(OctoberTuesday, group, shift);

        before.Figures.AbsentMinutes.ShouldBe(120);
        (after.Figures.LateMinutes, after.Figures.AbsentMinutes).ShouldBe((before.Figures.LateMinutes, before.Figures.AbsentMinutes));
    }

    [Fact]
    public async Task Manual_mode_of_a_later_version_does_not_skip_earlier_days()
    {
        var shift = DayShift();
        var group = LadderGroup(shift);
        var old = group.CurrentRules();
        group.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)> { (null, old), (VersionChange, old with { SettlementMode = SettlementMode.Manual }) });

        (await CalculateLate69Async(OctoberTuesday, group, shift)).SettlementMode.ShouldBe(SettlementMode.System);
        (await TryCalculateLate69Async(NovemberMonday, group, shift)).ShouldBeNull();
    }

    private static async Task<AttendanceDay> CalculateLate69Async(DateOnly date, AttendanceGroup group, Shift shift)
        => (await TryCalculateLate69Async(date, group, shift)).ShouldNotBeNull();

    /// <summary>当天 09:09 上班、17:00 下班。</summary>
    private static async Task<AttendanceDay?> TryCalculateLate69Async(DateOnly date, AttendanceGroup group, Shift shift)
    {
        var (start, end) = ScheduleGenerator.Window(date, shift.AsOf(date), Tz, 4);
        var schedule = new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, date,
            new ScheduleDecision(DayKind.ScheduledWorkday, group.Id, shift.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, start, end));
        var punches = new[] { (TimeSpan.FromMinutes(9 * 60 + 9), PunchType.CheckIn), (TimeSpan.FromHours(17), PunchType.CheckOut) }
            .Select(p => new PunchRecord(Guid.NewGuid(), null, Emp, LocalTime.ToUtc(date, p.Item1, Tz), PunchSource.WeCom, PunchKind.Normal, $"{date}|{p.Item1}", null, null)
                .SetWeComMarks(p.Item2, WeComPunchMark.None))
            .ToList();
        return (await CalculateAsync(date, schedule, punches, group, shift)).SingleOrDefault();
    }

    private static async Task<List<AttendanceDay>> CalculateAsync(DateOnly date, EmployeeDaySchedule schedule, List<PunchRecord> punches, AttendanceGroup group, Shift shift)
    {
        var schedules = new List<EmployeeDaySchedule> { schedule };
        var scheduleRepo = Substitute.For<IEmployeeDayScheduleRepository>();
        scheduleRepo.GetListAsync(Emp, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => schedules.Where(s => s.Date >= ci.ArgAt<DateOnly>(1) && s.Date <= ci.ArgAt<DateOnly>(2)).ToList());
        var punchRepo = Substitute.For<IPunchRecordRepository>();
        punchRepo.GetListAsync(Emp, Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>())
            .Returns(ci => punches.Where(p => p.PunchTimeUtc >= ci.ArgAt<DateTime>(1) && p.PunchTimeUtc < ci.ArgAt<DateTime>(2)).ToList());

        var leaves = Empty<ILeaveRequestRepository, LeaveRequest>();
        var outings = Empty<IOutingRequestRepository, OutingRequest>();
        var trips = Empty<IBusinessTripRequestRepository, BusinessTripRequest>();
        var makeups = Empty<IMakeupRequestRepository, MakeupRequest>();
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceGroup> { group });
        var shifts = Substitute.For<IShiftRepository>();
        shifts.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<Shift> { shift });
        var policies = Substitute.For<IRequestPolicyRepository>();
        policies.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<RequestPolicy>());
        var days = Substitute.For<IAttendanceDayRepository>();
        days.GetListAsync(Emp, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceDay>());
        var inserted = new List<AttendanceDay>();
        days.InsertAsync(Arg.Do<AttendanceDay>(inserted.Add), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ci => ci.ArgAt<AttendanceDay>(0));

        var settings = Substitute.For<ISettingProvider>();
        settings.GetOrNullAsync(AttendanceSettings.CalcHalfDaySplitTime).Returns("12:00");
        settings.GetOrNullAsync(AttendanceSettings.StandardWorkdayMinutes).Returns("480");
        settings.GetOrNullAsync(AttendanceSettings.CalcExemptHireDate).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcExemptLeaveDate).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcHalfDayByWorkMinutes).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcMultiSegmentWorkByOuterPunches).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcSegmentWorkByOnePunch).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcDeductRaisedLeaveFromWork).Returns("false");
        var tz = Substitute.For<ITenantTimeZoneProvider>();
        tz.GetAsync().Returns(Tz);
        var closed = Substitute.For<IClosedPeriodGuard>();
        closed.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(new List<ClosedRange>());
        var corrections = Substitute.For<ICorrectionRepository>();
        corrections.GetActiveConfirmationsAsync(Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceCorrection>());
        corrections.GetCalculationEffectsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(new List<AttendanceCorrection>());
        var batches = Substitute.For<IImportBatchRepository>();
        batches.GetPunchDataEndAsync(Arg.Any<CancellationToken>()).Returns((DateOnly?)null);
        batches.GetEmployeePunchDataEndsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, DateOnly>());

        var manager = new AttendanceDayManager(scheduleRepo, punchRepo, leaves, outings, trips, makeups, groups, shifts, policies, days, settings, tz, closed,
            new MakeupCutoffCalendar(Substitute.For<IAttendancePeriodRepository>(), settings, tz), corrections, new CorrectionEffectResolver(punchRepo),
            batches, Substitute.For<IEmployeeRepository>(),
            new CorrectionManager(corrections, punchRepo, leaves, outings, trips, closed, Substitute.For<IBlobContainer<CorrectionAttachmentContainer>>(), Substitute.For<IBackgroundJobManager>(),
                Substitute.For<IScheduleOverrideRepository>()));
        // 手工 new 出来的领域服务没有走容器的属性注入，Clock、CurrentTenant、Logger 要补上
        var clock = Substitute.For<IClock>();
        clock.Now.Returns(new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(clock);
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());

        await manager.CalculateEmployeeAsync(Emp, date, date, null);
        return inserted;
    }

    private static TRepo Empty<TRepo, TRequest>() where TRepo : class, IImportedRequestRepository<TRequest> where TRequest : ImportedRequestBase
    {
        var repo = Substitute.For<TRepo>();
        repo.GetListAsync(Arg.Any<Guid?>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<ImportedRequestStatus?>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<CancellationToken>())
            .Returns(new List<TRequest>());
        return repo;
    }
}
