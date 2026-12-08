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

/// <summary>只重算一天时，判游离卡用的配对仍要看到前后两天的卡：夜班的卡对跨出了这一天的窗口。</summary>
public class AttendanceDayManager_Pairing_Tests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly Guid Emp = Guid.NewGuid();

    [Fact]
    public async Task Recalculating_one_day_still_pairs_across_its_neighbours()
    {
        // emp01 7/13–7/15 排白班（窗口 04:00 至次日 04:00），实际连着上夜班
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "FX-0800-1730", "白班", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0)
            .SetPunchWindow(TimeSpan.FromHours(4), TimeSpan.FromHours(28));
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G", "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>());
        var schedules = new[] { 13, 14, 15 }.Select(d => Schedule(new DateOnly(2026, 7, d), group, shift)).ToList();
        var punches = Punches(
            "07-13 02:10下 03:31上 19:51上",
            "07-14 02:11下 03:48上 08:07下 19:49上",
            "07-15 02:06下 03:23上 08:16下 19:45上",
            "07-16 02:04下 03:30上 08:10下");

        var inserted = await RecalculateAsync(new DateOnly(2026, 7, 14), schedules, punches, group, shift);

        inserted.ShouldHaveSingleItem().Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();
    }

    private static EmployeeDaySchedule Schedule(DateOnly date, AttendanceGroup group, Shift shift)
    {
        var (start, end) = ScheduleGenerator.Window(date, shift, Tz, 4);
        return new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, date, new ScheduleDecision(DayKind.ScheduledWorkday, group.Id, shift.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, start, end));
    }

    /// <summary>"07-14 02:11下 03:48上"：那一天本地时刻的企微卡。</summary>
    private static List<PunchRecord> Punches(params string[] days)
    {
        var list = new List<PunchRecord>();
        foreach (var day in days)
        {
            var tokens = day.Split(' ');
            var date = DateOnly.ParseExact($"2026-{tokens[0]}", "yyyy-MM-dd");
            foreach (var t in tokens.Skip(1))
                list.Add(new PunchRecord(Guid.NewGuid(), null, Emp, LocalTime.ToUtc(date, TimeSpan.Parse(t[..5]), Tz), PunchSource.WeCom, PunchKind.Normal, $"{date}|{t}", null, null)
                    .SetWeComMarks(t.EndsWith('上') ? PunchType.CheckIn : PunchType.CheckOut, WeComPunchMark.None));
        }
        return list;
    }

    private static async Task<List<AttendanceDay>> RecalculateAsync(DateOnly date, List<EmployeeDaySchedule> schedules, List<PunchRecord> punches, AttendanceGroup group, Shift shift)
    {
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
        settings.GetOrNullAsync(AttendanceSettings.CalcHalfDayByWorkMinutes).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcMultiSegmentWorkByOuterPunches).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcSegmentWorkByOnePunch).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcDeductRaisedLeaveFromWork).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.StandardWorkdayMinutes).Returns("480");
        settings.GetOrNullAsync(AttendanceSettings.CalcExemptHireDate).Returns("false");
        settings.GetOrNullAsync(AttendanceSettings.CalcExemptLeaveDate).Returns("false");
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
        clock.Now.Returns(new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc));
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
