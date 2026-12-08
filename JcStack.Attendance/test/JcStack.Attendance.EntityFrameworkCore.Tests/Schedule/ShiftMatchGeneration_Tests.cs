using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ShiftMatchGeneration_Tests : ShiftMatchTestBase
{
    private readonly LoaderCalls _loaderCalls = new();

    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.AddSingleton(_loaderCalls);
        services.Replace(ServiceDescriptor.Transient<ShiftMatchEvidenceLoader, CountingLoader>());
    }

    [Fact]
    public async Task E1_Week_Of_Day_And_Night_Punches_Is_Matched_Day_By_Day()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        await InsertPunchesAsync(DayPunches(Mon).Concat(DayPunches(Mon.AddDays(1))).Concat(DayPunches(Mon.AddDays(2)))
            .Concat(NightPunches(Mon.AddDays(3))).Concat(NightPunches(Fri)).ToArray());

        await RecalculateAsync(Mon, Fri);

        var rows = await RowsAsync(Mon, Fri);
        for (var d = Mon; d <= Fri; d = d.AddDays(1))
        {
            rows[d].ShiftId.ShouldBe(d < Mon.AddDays(3) ? day : night, $"{d}");
            rows[d].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch, $"{d}");
        }
        var thursday = (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(Emp, Mon.AddDays(3), Mon.AddDays(3)))).Single();
        thursday.Figures.LateMinutes.ShouldBe(0);
        thursday.ShiftId.ShouldBe(night);
    }

    [Fact]
    public async Task E2_Correction_Check_In_Rematches_A_Pending_Day_Before_Recalculating()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        await RecalculateAsync(NextMon, NextMon);
        (await RowsAsync(NextMon, NextMon))[NextMon].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);

        // 新建纠正会在提交后跑 RecalculateAfterCorrectionJob
        await GetRequiredService<ICorrectionAppService>().CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = Emp, Kind = CorrectionKind.AddPunch, PunchAtLocal = NextMon.ToDateTime(new TimeOnly(7, 55)),
            PunchSide = PunchType.CheckIn, Reason = "设备故障漏打上班卡"
        });

        var row = (await RowsAsync(NextMon, NextMon))[NextMon];
        row.ShiftId.ShouldBe(day);
        row.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        var result = (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(Emp, NextMon, NextMon))).Single();
        result.ShiftId.ShouldBe(day);
    }

    /// <summary>预览与提交后的重算同一口径：只打了下班卡的天按默认班次判、缺上班卡，补上班卡的预览要按草稿重新匹配后把上午那段算进工时。</summary>
    [Fact]
    public async Task Preview_Of_A_Check_In_On_A_Day_With_Only_Check_Outs_Counts_The_Morning()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        await InsertPunchesAsync((NextMon, 0, 11, 42, PunchType.CheckOut), (NextMon, 0, 17, 35, PunchType.CheckOut));
        await RecalculateAsync(NextMon, NextMon);
        (await RowsAsync(NextMon, NextMon))[NextMon].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByDefault);

        var preview = (await WithUnitOfWorkAsync(() => GetRequiredService<AttendanceDayManager>().PreviewCorrectionAsync(new CorrectionDraft(Emp, NextMon, NextMon,
            new AddPunchPayload(LocalTime.ToUtc(NextMon.ToDateTime(new TimeOnly(7, 55)), Tz), PunchKind.Normal, true, PunchType.CheckIn), "设备故障漏打上班卡")))).Single();

        preview.Before.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeTrue();
        preview.After.TotalWorkMinutes.ShouldBeGreaterThan(preview.Before.TotalWorkMinutes);
        preview.After.PunchCount.ShouldBe(3);
        preview.After.LateMinutes.ShouldBe(0);
    }

    /// <summary>撤销那张定下班次的补卡，预览要回到「只有下班卡、按默认班次判、缺上班卡」。</summary>
    [Fact]
    public async Task Preview_Of_Revoking_The_Matched_Check_In_Returns_To_Missing_Check_In()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        await InsertPunchesAsync((NextMon, 0, 11, 42, PunchType.CheckOut), (NextMon, 0, 17, 35, PunchType.CheckOut));
        await RecalculateAsync(NextMon, NextMon);
        var created = await GetRequiredService<ICorrectionAppService>().CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = Emp, Kind = CorrectionKind.AddPunch, PunchAtLocal = NextMon.ToDateTime(new TimeOnly(7, 55)),
            PunchSide = PunchType.CheckIn, Reason = "设备故障漏打上班卡"
        });
        (await RowsAsync(NextMon, NextMon))[NextMon].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);

        var preview = (await GetRequiredService<ICorrectionAppService>().PreviewRevokeAsync(created.Id)).Days.Single();

        preview.After.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeTrue();
        preview.After.TotalWorkMinutes.ShouldBeLessThan(preview.Before.TotalWorkMinutes);
    }

    /// <summary>次日没有上班卡时挂起并带着默认白班的窗口，夜班次日早上的下班卡仍归夜班，不能被这个占位白班抢走。</summary>
    [Fact]
    public async Task Night_Checkout_Is_Not_Taken_By_A_Pending_Next_Day()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        await InsertPunchesAsync(NightPunches(Mon));

        await RecalculateAsync(Mon, Mon.AddDays(1));

        var rows = await RowsAsync(Mon, Mon.AddDays(1));
        rows[Mon].ShiftId.ShouldBe(night);
        rows[Mon.AddDays(1)].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);
        var monday = (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(Emp, Mon, Mon))).Single();
        monday.Figures.PunchCount.ShouldBe(4);
        monday.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckOut).ShouldBeFalse();
        monday.Figures.EarlyLeaveMinutes.ShouldBe(0);
    }

    /// <summary>定下当天班次的那张上班卡必须归当天：前一日是靠夜班请假定下的晚班，窗口一直伸到次日中午，
    /// 若仍按夜班末段结束后一分钟（08:01）分界，07:57 的上班卡会被前一日拿走，前一日报班次不符、当天报缺上班卡。</summary>
    [Fact]
    public async Task Check_In_That_Decided_The_Day_Shift_Stays_With_That_Day()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        var tue = Mon.AddDays(1);
        var wed = Mon.AddDays(2);
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(
            new LeaveRequest(Guid.NewGuid(), null, Emp, "202601060001", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, tue, wed, null, null,
                    LocalTime.ToUtc(tue.ToDateTime(new TimeOnly(20, 0)), Tz), LocalTime.ToUtc(wed.ToDateTime(new TimeOnly(6, 0)), Tz), "10小时", 10m, DurationUnit.Hours)));
        await InsertPunchesAsync(NightPunches(Mon).Concat(new[]
        {
            (wed, 0, 7, 57, PunchType.CheckIn), (wed, 0, 11, 42, PunchType.CheckOut), (wed, 0, 13, 5, PunchType.CheckIn), (wed, 0, 17, 35, PunchType.CheckOut)
        }).ToArray());

        await RecalculateAsync(Mon, wed);

        var rows = await RowsAsync(Mon, wed);
        rows[tue].ShiftId.ShouldBe(night);
        rows[tue].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest);
        rows[wed].ShiftId.ShouldBe(day);
        rows[wed].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        rows[wed].WindowStartUtc.ShouldBeLessThanOrEqualTo(LocalTime.ToUtc(wed.ToDateTime(new TimeOnly(7, 57)), Tz));
        rows[tue].WindowEndUtc.ShouldBeLessThanOrEqualTo(rows[wed].WindowStartUtc);
        var days = (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(Emp, tue, wed))).ToDictionary(d => d.Date);
        days[tue].Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
        days[wed].Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeFalse();
        days[wed].Figures.PunchCount.ShouldBe(4);
    }

    /// <summary>定班次的上班卡晚于夜班末段结束时，分界仍是末段结束后一分钟：夜班 08:00 的下班卡留给夜班。</summary>
    [Fact]
    public async Task Late_Matching_Check_In_Keeps_The_Night_End_Boundary()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        var tue = Mon.AddDays(1);
        await InsertPunchesAsync(
            (Mon, 0, 19, 50, PunchType.CheckIn), (Mon, 1, 2, 5, PunchType.CheckOut), (Mon, 1, 3, 55, PunchType.CheckIn), (Mon, 1, 8, 0, PunchType.CheckOut),
            (tue, 0, 8, 20, PunchType.CheckIn), (tue, 0, 11, 42, PunchType.CheckOut), (tue, 0, 13, 5, PunchType.CheckIn), (tue, 0, 17, 35, PunchType.CheckOut));

        await RecalculateAsync(Mon, tue);

        var rows = await RowsAsync(Mon, tue);
        rows[Mon].ShiftId.ShouldBe(night);
        rows[tue].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        rows[tue].WindowStartUtc.ShouldBe(LocalTime.ToUtc(tue.ToDateTime(new TimeOnly(8, 1)), Tz));
        rows[Mon].WindowEndUtc.ShouldBe(rows[tue].WindowStartUtc);
        var monday = (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(Emp, Mon, Mon))).Single();
        monday.Figures.PunchCount.ShouldBe(4);
        monday.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckOut).ShouldBeFalse();
    }

    /// <summary>连上两个夜班、第一晚班内凌晨回来的上班卡正好落在白班时段起点：第二天仍按当晚的上班卡定晚班，第一晚的四张卡都留在第一晚。</summary>
    [Fact]
    public async Task Night_ReEntry_On_The_Day_Window_Start_Does_Not_Turn_The_Next_Day_Into_A_Day_Shift()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        var tue = Mon.AddDays(1);
        await InsertPunchesAsync(
            (Mon, 0, 19, 50, PunchType.CheckIn), (Mon, 1, 3, 0, PunchType.CheckOut), (Mon, 1, 4, 0, PunchType.CheckIn), (Mon, 1, 8, 5, PunchType.CheckOut),
            (tue, 0, 19, 55, PunchType.CheckIn), (tue, 1, 2, 45, PunchType.CheckOut));

        await RecalculateAsync(Mon, tue);

        var rows = await RowsAsync(Mon, tue);
        rows[Mon].ShiftId.ShouldBe(night);
        rows[tue].ShiftId.ShouldBe(night);
        rows[tue].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        var days = (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(Emp, Mon, tue))).ToDictionary(d => d.Date);
        days[Mon].Figures.PunchCount.ShouldBe(4);
        days[tue].Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
    }

    /// <summary>早上一张没配上对的上班卡不定班次：按配上对的晚班上班卡定晚班，晚班的卡不落进白班窗口，不判班次与打卡不符。</summary>
    [Fact]
    public async Task Lone_Morning_Check_In_Does_Not_Turn_A_Full_Night_Into_A_Day_Shift()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        await InsertPunchesAsync((Mon, 0, 7, 31, PunchType.CheckIn),
            (Mon, 0, 19, 45, PunchType.CheckIn), (Mon, 1, 0, 0, PunchType.CheckOut), (Mon, 1, 1, 20, PunchType.CheckIn), (Mon, 1, 8, 0, PunchType.CheckOut));

        await RecalculateAsync(Mon, Mon);

        var row = (await RowsAsync(Mon, Mon))[Mon];
        row.ShiftId.ShouldBe(night);
        row.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        var monday = (await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(Emp, Mon, Mon))).Single();
        monday.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
        monday.Figures.LateMinutes.ShouldBe(0);
    }

    [Fact]
    public async Task E5_Probe_Does_Not_Report_Matched_Days_As_Stale()
    {
        var (day, night) = await SeedShiftsAsync();
        await SeedMatchGroupAsync(day, night);
        await InsertPunchesAsync(DayPunches(Mon).Concat(NightPunches(Mon.AddDays(1))).ToArray());
        await RecalculateAsync(Mon, Fri);

        var issues = await WithUnitOfWorkAsync(() => GetRequiredService<ScheduleManager>().ProbeConfigurationAsync(new[] { Emp }, Mon, Fri));

        issues.ShouldNotContain(i => i.ErrorCode == AttendanceErrorCodes.ScheduleStale);
    }

    [Fact]
    public async Task Assignment_Change_Matches_Only_Days_In_The_Match_Group()
    {
        var (day, night) = await SeedShiftsAsync();
        var switchDate = Mon.AddDays(3);
        await SeedGroupAsync(Emp, expiryDate: switchDate.AddDays(-1));
        await SeedMatchGroupAsync(day, night, switchDate);
        await InsertPunchesAsync(Enumerable.Range(0, 5).SelectMany(i => DayPunches(Mon.AddDays(i))).ToArray());

        await RecalculateAsync(Mon, Fri);

        var rows = await RowsAsync(Mon, Fri);
        for (var d = Mon; d < switchDate; d = d.AddDays(1)) rows[d].DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern, $"{d}");
        for (var d = switchDate; d <= Fri; d = d.AddDays(1)) rows[d].DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch, $"{d}");
    }

    [Fact]
    public async Task Groups_Without_ShiftMatch_Generate_Identical_Rows()
    {
        await SeedGroupAsync(Emp);
        await InsertPunchesAsync(DayPunches(Mon));
        await RecalculateAsync(Mon, Fri);
        _loaderCalls.Count = 0;

        var result = await WithUnitOfWorkAsync(() => GetRequiredService<ScheduleManager>().GenerateAsync(new[] { Emp }, Mon, Fri));

        result.DaysChanged.ShouldBe(0);
        _loaderCalls.Count.ShouldBe(0);
    }

    /// <summary>分配期间被直接改过、排班行已过期（不经应用服务，不触发重排）；纠正后的重算必须按重排后的行核算：
    /// 缩短时删掉的天不该留下日结果，提前时新补的天要算出日结果。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Correction_Recalculates_On_The_Regenerated_Rows(bool shorten)
    {
        var thu = Mon.AddDays(3);
        await SeedGroupAsync(Emp, effectiveDate: shorten ? new DateOnly(2026, 1, 1) : thu);
        await RecalculateAsync(Mon, Fri);
        var dayRepo = GetRequiredService<IAttendanceDayRepository>();
        (await WithUnitOfWorkAsync(() => dayRepo.GetListAsync(Emp, Mon, Fri))).Count.ShouldBe(shorten ? 5 : 2);

        await WithUnitOfWorkAsync(async () =>
        {
            var repo = GetRequiredService<IEmployeeAssignmentRepository>();
            var assignment = (await repo.GetListByEmployeeAsync(Emp)).Single();
            assignment.SetPeriod(shorten ? assignment.EffectiveDate : new DateOnly(2026, 1, 1), shorten ? thu.AddDays(-1) : null);
            await repo.UpdateAsync(assignment);
        });

        // 纠正落在周四，job 重算周三到周五
        await GetRequiredService<ICorrectionAppService>().CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = Emp, Kind = CorrectionKind.AddPunch, PunchAtLocal = thu.ToDateTime(new TimeOnly(7, 55)), Reason = "设备故障漏打上班卡"
        });

        var days = (await WithUnitOfWorkAsync(() => dayRepo.GetListAsync(Emp, Mon, Fri))).Select(d => d.Date).ToList();
        if (shorten) days.ShouldBe(new[] { Mon, Mon.AddDays(1), Mon.AddDays(2) }, ignoreOrder: true);
        else days.ShouldContain(Mon.AddDays(2));
    }

    public sealed class LoaderCalls { public int Count; }

    public class CountingLoader : ShiftMatchEvidenceLoader
    {
        private readonly LoaderCalls _calls;

        public CountingLoader(LoaderCalls calls, IPunchRecordRepository punches, ILeaveRequestRepository leaves, IOutingRequestRepository outings,
            IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups, ICorrectionRepository corrections, CorrectionEffectResolver effects,
            MakeupCutoffCalendar cutoffs, ITenantTimeZoneProvider tenantTimeZone)
            : base(punches, leaves, outings, trips, makeups, corrections, effects, cutoffs, tenantTimeZone) => _calls = calls;

        public override Task<IReadOnlyDictionary<Guid, MatchEvidence>> LoadAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls.Count);
            return base.LoadAsync(employeeIds, from, to, ct);
        }
    }
}
