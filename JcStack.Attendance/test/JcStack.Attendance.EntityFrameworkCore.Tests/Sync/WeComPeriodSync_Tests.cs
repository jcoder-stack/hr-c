using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Localization;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComPeriodSync_Tests : AttendanceEntityFrameworkCoreTestBase
{
    // 测试时钟停在 2026-01-15 00:00Z（上海 08:00）；周期取已过去的周一到周五
    private static readonly DateOnly From = Jan(5), To = Jan(9);
    private const string AccountA = AttendanceTestData.EmployeeAWeComId;
    private const string AccountB = "lisi";
    private static readonly Guid A = AttendanceTestData.EmployeeAId, B = AttendanceTestData.EmployeeBId;

    private readonly WeComAttendanceSyncRunner _runner;
    private readonly IWeComClient _client;

    public WeComPeriodSync_Tests()
    {
        _runner = GetRequiredService<WeComAttendanceSyncRunner>();
        _client = GetRequiredService<IWeComClient>();
    }

    private static DateOnly Jan(int day) => new(2026, 1, day);
    private static DateTime At(int day, double hour) => new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc).AddHours(hour);

    private async Task ConfigureAsync()
    {
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComCorpId, "corp");
        await settings.SetGlobalAsync(AttendanceSettings.WeComAppSecret, "secret");
        await settings.SetGlobalAsync(AttendanceSettings.WeComSyncFrom, "2026-01-01");
        await settings.SetGlobalAsync(LocalizationSettingNames.DefaultLanguage, "zh-Hans");
        Members((AccountA, AttendanceTestData.EmployeeAName));
        Punches();
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        Approvals();
    }

    private void Members(params (string Account, string Name)[] members)
        => _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(members.Select(m => new WeComMember(m.Account, m.Name)).ToList());

    /// <summary>和真实接口一样只返回被请求账号的卡。</summary>
    private void Punches(params WeComPunch[] punches)
        => _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => punches.Where(p => call.ArgAt<IReadOnlyList<string>>(1).Contains(p.UserId)).ToList());

    /// <summary>企微已没有这些账号：单独查报无效，混批时被略过。</summary>
    private void Gone(params string[] accounts)
        => _client.FindGoneAccountsAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<IReadOnlyList<string>>(1).Where(accounts.Contains).ToList());

    private Task<Employee> EmployeeAsync(Guid id) => WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().GetAsync(id));

    private static WeComPunch[] FullWeekOf(string account) => Enumerable.Range(5, 5)
        .SelectMany(day => new[]
        {
            new WeComPunch(account, 1, "白班", "上班打卡", "", At(day, 0), At(day, 0)),
            new WeComPunch(account, 1, "白班", "下班打卡", "", At(day, 9.5), At(day, 9.5))
        })
        .ToArray();

    private void Approvals(params WeComApproval[] approvals)
    {
        var bySpNo = approvals.ToDictionary(a => a.SpNo);
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(3) == 1 ? bySpNo.Keys.ToList() : new List<string>());
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new WeComApprovalLookup(bySpNo[call.ArgAt<string>(1)], 0, null));
    }

    private static WeComApproval Vacation(string spNo, string account, DateTime beginUtc, DateTime endUtc)
        => new(spNo, 2, account, At(1, 1), At(1, 2), new WeComVacation("事假", new WeComDateRange("hour", beginUtc, endUtc, (long)(endUtc - beginUtc).TotalSeconds)), null, null);

    private Task BindAsync(Guid employeeId, string account) => WithUnitOfWorkAsync(async () =>
    {
        var employees = GetRequiredService<IEmployeeRepository>();
        var employee = await employees.GetAsync(employeeId);
        employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        await employees.UpdateAsync(employee);
    });

    /// <summary>周一到周五 08:00–17:30 的固定班，给这些员工排上。</summary>
    private Task AssignShiftAsync(params Guid[] employeeIds) => WithUnitOfWorkAsync(async () =>
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "S1", "S", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G1", "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        await GetRequiredService<IShiftRepository>().InsertAsync(shift);
        await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group);
        foreach (var id in employeeIds)
            await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, id, group.Id, new DateOnly(2025, 12, 1), null, AssignmentSource.Manual, null));
    });

    private Task<ImportBatch> ImportPunchFileAsync(string account, string name, params (DateOnly Date, double Hour, string Type)[] rows)
        => GetRequiredService<AttendanceImportPipeline>().RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, new PunchParseResult(
            rows.Select((r, i) => new PunchRow(i + 1, account, name, "公司/组A", null, r.Type, r.Date, TimeSpan.FromHours(r.Hour), false, "正常")).ToList(),
            Array.Empty<ImportRowError>(), new List<PunchSnapshotRow>(), DeclaredUtcOffsetHours: null)));

    private async Task<Guid> QueueAsync()
    {
        var run = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-01", null, At(14, 0));
        await WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().InsertAsync(run));
        return run.Id;
    }

    private async Task<SyncRun> SyncAsync(DateOnly? to = null, DateOnly? periodTo = null)
    {
        var id = await QueueAsync();
        await _runner.RunForPeriodAsync(id, From, to ?? To, From, periodTo ?? to ?? To);
        return await RunRecordAsync(id);
    }

    private Task<SyncRun> RunRecordAsync(Guid id) => WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetAsync(id, includeDetails: true));
    private Task<List<ImportBatch>> BatchesAsync() => WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().GetListAsync());
    private Task<DateOnly?> PunchDataEndAsync() => WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().GetPunchDataEndAsync());
    private Task<List<RecalculationRun>> RecalculationsAsync() => WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetListAsync());
    private Task<List<LeaveRequest>> LeavesAsync() => WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync());
    private Task<List<AttendanceDay>> DaysAsync(Guid employeeId) => WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(employeeId, From, To));
    private Task<List<PunchRecord>> PunchesOfAsync(Guid employeeId) => WithUnitOfWorkAsync(async () =>
        (await GetRequiredService<IPunchRecordRepository>().GetListAsync()).Where(p => p.EmployeeId == employeeId).ToList());
    private Task<PeriodFreshness> FreshnessAsync() => WithUnitOfWorkAsync(() =>
        GetRequiredService<PeriodFreshnessChecker>().CheckAsync(new AttendancePeriod(Guid.NewGuid(), null, "2026-01", From, To)));

    private static LeaveRequest ApprovedLeave(string spNo, Guid employeeId, DateOnly date, DateTime submittedUtc)
    {
        var leave = new LeaveRequest(Guid.NewGuid(), null, employeeId, spNo, null);
        leave.SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, date, date, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1, DurationUnit.Days);
        leave.SetApprovalInfo(submittedUtc, submittedUtc, null, null);
        leave.SetStatus(ImportedRequestStatus.Approved);
        return leave;
    }

    [Fact]
    public async Task Sync_covers_matched_people_and_recalculates_the_period()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        await ConfirmStillEmployedAsync(B);
        await AssignShiftAsync(A, B);
        var december = new DateOnly(2025, 12, 1);
        var file = await ImportPunchFileAsync(AccountB, AttendanceTestData.EmployeeBName, (december, 8, "上班打卡"), (december, 17.5, "下班打卡"));
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(
            ApprovedLeave("OLD-B", B, new DateOnly(2025, 12, 2), new DateTime(2025, 11, 20, 0, 0, 0, DateTimeKind.Utc))));
        var punchesB = await PunchesOfAsync(B);
        punchesB.Count.ShouldBe(2);
        Gone(AccountB);
        Punches(FullWeekOf(AccountA).Concat(FullWeekOf(AccountB)).ToArray());
        Approvals(Vacation("NEW-A", AccountA, At(6, 2), At(6, 4)));

        var run = await SyncAsync();

        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        (await PunchesOfAsync(A)).Count.ShouldBe(10);
        (await LeavesAsync()).ShouldContain(l => l.ExternalRecordId == "NEW-A" && l.EmployeeId == A);
        (await PunchesOfAsync(B)).Select(p => p.Id).ShouldBe(punchesB.Select(p => p.Id), ignoreOrder: true);
        (await LeavesAsync()).Single(l => l.ExternalRecordId == "OLD-B").Status.ShouldBe(ImportedRequestStatus.Approved);

        var recalculation = (await RecalculationsAsync()).ShouldHaveSingleItem();
        recalculation.FromEmployeeSync.ShouldBeFalse();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((From, To));
        recalculation.EmployeeIds.ShouldBe(new[] { A, B }, ignoreOrder: true);

        (run.CoveredEmployees, run.RosterActiveEmployees).ShouldBe((1, 2));
        (run.Members, run.PunchesCreated, run.ApprovalsCreated).ShouldBe((1, 10, 1));
        var needsFile = run.Items.Single(i => i.Type == SyncRunItemType.NeedsFileUpload);
        needsFile.WeComAccount.ShouldBe(AccountB);
        needsFile.EmployeeId.ShouldBe(B);
        needsFile.Message.ShouldContain(AttendanceTestData.EmployeeBName);
        needsFile.Message.ShouldContain("在职");
        needsFile.Message.ShouldContain("2025-12-01");
        needsFile.Message.ShouldContain("之后的日子按旷工核算");

        (await PunchDataEndAsync()).ShouldBe(To);
        var batches = (await BatchesAsync()).Where(b => b.Id != file.Id).ToList();
        batches.ShouldAllBe(b => b.Origin == ImportBatchOrigin.Sync && b.SyncRunId == run.Id && b.EmployeeId == null && b.DataFrom == From && b.DataTo == To);
        batches.Select(b => b.Kind).ShouldBe(new[] { ImportKind.Punch, ImportKind.Leave }, ignoreOrder: true);
    }

    [Fact]
    public async Task Cards_on_a_day_missing_from_the_day_report_are_not_written_and_are_kept_for_viewing()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        Punches(FullWeekOf(AccountA));
        var missing = new DateTime(2026, 1, 6, 16, 0, 0, DateTimeKind.Utc);
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<WeComDayRule>)WeComDayRuleStubs.EveryDay(call).Where(r => r.DateUtc != missing)
                .Append(new WeComDayRule("someone-else", missing, "", Array.Empty<WeComShiftSegment>())).ToList());

        var run = await SyncAsync();

        (await PunchesOfAsync(A)).Count.ShouldBe(8);
        run.Items.ShouldNotContain(i => i.Type == SyncRunItemType.PunchDayNotInReport);
        var unwritten = await UnwrittenAsync();
        unwritten.ShouldAllBe(p => p.EmployeeId == A && p.Date == Jan(7) && p.SyncRunId == run.Id);
        unwritten.Select(p => p.PunchTimeUtc).ShouldBe(new[] { At(7, 0), At(7, 9.5) }, ignoreOrder: true);
    }

    private Task<List<WeComUnwrittenPunch>> UnwrittenAsync() => WithUnitOfWorkAsync(() => GetRequiredService<IWeComUnwrittenPunchRepository>().GetListAsync());

    private async Task PrepareTwoPeopleAsync()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        await AssignShiftAsync(A, B);
        Members((AccountA, AttendanceTestData.EmployeeAName), (AccountB, AttendanceTestData.EmployeeBName));
        Punches(FullWeekOf(AccountA).Concat(FullWeekOf(AccountB)).ToArray());
    }

    [Fact]
    public async Task Dropped_punches_are_kept_for_viewing_until_the_report_appears()
    {
        await PrepareTwoPeopleAsync();
        DayReports((user, day) => user == AccountB && day == Jan(7));
        for (var i = 0; i < 2; i++)
        {
            var run = await SyncAsync();

            run.Items.ShouldNotContain(x => x.Type == SyncRunItemType.PunchDayNotInReport);
            (await PunchesOfAsync(B)).Count.ShouldBe(8);
            (await UnwrittenAsync()).Select(p => (p.EmployeeId, p.Date, p.PunchTimeUtc, p.SyncRunId)).ShouldBe(
                new[] { (B, Jan(7), At(7, 0), run.Id), (B, Jan(7), At(7, 9.5), run.Id) }, ignoreOrder: true);
        }

        DayReports((_, _) => false);
        await SyncAsync();

        (await PunchesOfAsync(B)).Count.ShouldBe(10);
        (await UnwrittenAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Person_without_any_report_row_is_flagged_and_keeps_stored_cards()
    {
        await PrepareTwoPeopleAsync();
        DayReports((_, _) => false);
        await SyncAsync();

        Punches(FullWeekOf(AccountB));
        DayReports((user, _) => user == AccountA);
        var run = await SyncAsync();

        run.Items.Where(IsReportIssue).Select(i => (i.Type, i.EmployeeId, i.WeComAccount))
            .ShouldBe(new[] { (SyncRunItemType.PunchDayNotInReport, (Guid?)A, (string?)AccountA) });
        (await PunchesOfAsync(A)).Count.ShouldBe(10);
    }

    [Fact]
    public async Task Night_punch_outside_the_period_is_not_stored()
    {
        await PrepareTwoPeopleAsync();
        await ScheduleLastDayAsync(A, To, At(9, 25));
        // 上海 1 月 10 日 02:00，晚于同步终点
        Punches(FullWeekOf(AccountA).Append(new WeComPunch(AccountA, 1, "白班", "下班打卡", "", At(9, 18), null)).ToArray());
        DayReports((user, day) => user == AccountA && day >= To);

        await SyncAsync();

        (await PunchesOfAsync(A)).Count.ShouldBe(8);
        (await UnwrittenAsync()).Select(p => (p.Date, p.PunchTimeUtc)).ShouldBe(new[] { (To, At(9, 0)), (To, At(9, 9.5)) }, ignoreOrder: true);
    }

    [Fact]
    public async Task Unwritten_punches_of_a_closed_period_stay_as_they_were()
    {
        await PrepareTwoPeopleAsync();
        DayReports((user, day) => user == AccountB && day == Jan(7));
        await SyncAsync();
        var before = (await UnwrittenAsync()).Select(p => p.Id).ToList();
        before.Count.ShouldBe(2);
        await WithUnitOfWorkAsync(async () =>
        {
            var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-01", From, To);
            period.Close(null, At(14, 0), 480);
            await GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period);
        });

        DayReports((user, day) => user == AccountB && day == Jan(8));
        await SyncAsync();

        (await UnwrittenAsync()).Select(p => p.Id).ShouldBe(before, ignoreOrder: true);
    }

    /// <summary>每人每天都有带规则 id 的日报行，除了 <paramref name="isMissing"/> 指定的。</summary>
    private void DayReports(Func<string, DateOnly, bool> isMissing)
        => _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<WeComDayRule>)WeComDayRuleStubs.EveryDay(call)
                .Where(r => !isMissing(r.UserId, DateOnly.FromDateTime(r.DateUtc.AddHours(8))))
                .Select(r => r with { GroupName = "白班", GroupId = 7 }).ToList());

    private static bool IsReportIssue(SyncRunItem item) => item.Type is SyncRunItemType.PunchDayNotInReport or SyncRunItemType.ApiPunchRemoved;

    [Fact]
    public async Task Cards_wait_for_the_day_report_and_are_judged_once_others_have_it()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        await AssignShiftAsync(A, B);
        Members((AccountA, AttendanceTestData.EmployeeAName), (AccountB, AttendanceTestData.EmployeeBName));
        Punches(FullWeekOf(AccountA).Concat(FullWeekOf(AccountB)).ToArray());

        DayReports((_, day) => day == To);
        for (var i = 0; i < 2; i++)
        {
            (await SyncAsync()).Items.ShouldNotContain(x => IsReportIssue(x));
            (await PunchesOfAsync(A)).Count.ShouldBe(10);
            (await PunchesOfAsync(B)).Count.ShouldBe(10);
        }

        DayReports((user, day) => user == AccountA && day == To);
        var judged = await SyncAsync();

        judged.Items.Where(IsReportIssue).Select(x => (x.Type, x.WeComAccount)).ShouldBe(
            new[] { (SyncRunItemType.ApiPunchRemoved, (string?)AccountA) });
        (await UnwrittenAsync()).Select(p => (p.EmployeeId, p.Date)).ShouldBe(new[] { (A, To), (A, To) });
        (await PunchesOfAsync(A)).Count.ShouldBe(8);
        (await PunchesOfAsync(B)).Count.ShouldBe(10);
    }

    [Fact]
    public async Task A_day_report_lost_for_everyone_removes_nothing_although_it_was_stored_before()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        Punches(FullWeekOf(AccountA));
        DayReports((_, _) => false);
        await SyncAsync();

        DayReports((_, day) => day == Jan(7));
        var run = await SyncAsync();

        run.Items.ShouldNotContain(x => IsReportIssue(x));
        (await PunchesOfAsync(A)).Count.ShouldBe(10);
    }

    [Fact]
    public async Task Api_cards_follow_the_api_on_repeat_syncs_and_are_written_back_when_they_return()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        Punches(FullWeekOf(AccountA));
        (await SyncAsync()).PunchesCreated.ShouldBe(10);
        (await PunchesOfAsync(A)).ShouldAllBe(p => p.IsApiSynced);

        var withoutFriday = FullWeekOf(AccountA).Where(p => p.CheckinTimeUtc.Day != 9).ToArray();
        var changed = withoutFriday.Select(p => p.CheckinTimeUtc == At(5, 0) ? p with { ExceptionType = "时间异常" } : p).ToArray();
        Punches(changed);
        var removed = await SyncAsync();

        (await PunchesOfAsync(A)).Count.ShouldBe(8);
        (await PunchesOfAsync(A)).Single(p => p.PunchTimeUtc == At(5, 0)).Remark.ShouldContain("时间异常");
        var item = removed.Items.Single(i => i.Type == SyncRunItemType.ApiPunchRemoved);
        (item.EmployeeId, item.WeComAccount).ShouldBe((A, AccountA));
        item.Message.ShouldContain("2026-01-09");
        var fridayAfter = (await DaysAsync(A)).Single(d => d.Date == Jan(9));
        fridayAfter.Figures.AbsentMinutes.ShouldBeGreaterThan(0);

        Punches(FullWeekOf(AccountA));
        (await SyncAsync()).PunchesCreated.ShouldBe(2);
        (await PunchesOfAsync(A)).Count.ShouldBe(10);
    }

    [Fact]
    public async Task Card_also_in_a_file_belongs_to_the_file_and_sync_no_longer_removes_it()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        Punches(FullWeekOf(AccountA));
        await SyncAsync();

        await ImportPunchFileAsync(AccountA, AttendanceTestData.EmployeeAName, (Jan(5), 8, "上班打卡"));
        var adopted = (await PunchesOfAsync(A)).Single(p => p.PunchTimeUtc == At(5, 0));
        adopted.IsApiSynced.ShouldBeFalse();

        Punches();
        await SyncAsync();

        (await PunchesOfAsync(A)).ShouldHaveSingleItem().Id.ShouldBe(adopted.Id);
    }

    [Fact]
    public async Task File_cards_the_api_does_not_return_are_not_touched()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        await ImportPunchFileAsync(AccountA, AttendanceTestData.EmployeeAName, (Jan(5), 8, "上班打卡"), (Jan(5), 17.5, "下班打卡"));
        Punches();

        var run = await SyncAsync();

        (await PunchesOfAsync(A)).Count.ShouldBe(2);
        run.Items.ShouldNotContain(i => i.Type == SyncRunItemType.ApiPunchRemoved);
    }

    [Fact]
    public async Task People_the_api_does_not_know_are_absent_until_their_file_arrives()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        Gone(AccountB);
        await AssignShiftAsync(A, B);
        Punches(FullWeekOf(AccountA));

        var run = await SyncAsync();

        run.Items.Single(i => i.Type == SyncRunItemType.NeedsFileUpload).Message.ShouldContain("没有导入过打卡文件，当前按旷工核算");
        var daysA = await DaysAsync(A);
        daysA.Count.ShouldBe(5);
        daysA.ShouldAllBe(d => d.Figures.AbsentMinutes == 0);
        var absentB = await DaysAsync(B);
        absentB.Count.ShouldBe(5);
        absentB.ShouldAllBe(d => d.Figures.AbsentMinutes > 0);

        var rows = Enumerable.Range(5, 5).SelectMany(day => new[] { (Jan(day), 8d, "上班打卡"), (Jan(day), 17.5d, "下班打卡") }).ToArray();
        await ImportPunchFileAsync(AccountB, AttendanceTestData.EmployeeBName, rows);
        await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(From, To, null));

        var correctedB = await DaysAsync(B);
        correctedB.Count.ShouldBe(5);
        correctedB.ShouldAllBe(d => d.Figures.AbsentMinutes == 0);
    }

    [Fact]
    public async Task Needs_file_item_does_not_claim_absence_when_the_file_reaches_the_range_end()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        Gone(AccountB);
        await ImportPunchFileAsync(AccountB, AttendanceTestData.EmployeeBName, (To, 8, "上班打卡"));

        var run = await SyncAsync();

        var message = run.Items.Single(i => i.Type == SyncRunItemType.NeedsFileUpload).Message;
        message.ShouldContain("已有文件数据");
        message.ShouldNotContain("按旷工核算");
    }

    [Fact]
    public async Task Needs_file_item_names_the_provisional_leave_date()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        Gone(AccountB);

        var run = await SyncAsync();

        run.Items.Single(i => i.Type == SyncRunItemType.NeedsFileUpload).Message.ShouldContain("2026-01-15");
        run.CoveredEmployees.ShouldBe(1);
    }

    [Fact]
    public async Task Needs_file_item_names_the_leave_date()
    {
        await ConfigureAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var b = await employees.GetAsync(B);
            b.Terminate(Jan(7));
            await employees.UpdateAsync(b);
        });

        var run = await SyncAsync();

        var item = run.Items.Single(i => i.Type == SyncRunItemType.NeedsFileUpload);
        item.WeComAccount.ShouldBeNull();
        item.Message.ShouldContain("2026-01-07");
        item.Message.ShouldNotContain("在职");
    }

    [Fact]
    public async Task Unmatched_account_is_not_requested_or_stored()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        Members((AccountA, AttendanceTestData.EmployeeAName), ("wangwu", "王五"));
        Punches(FullWeekOf(AccountA).Concat(FullWeekOf("wangwu")).ToArray());
        Approvals(Vacation("C1", "wangwu", At(6, 2), At(6, 4)));

        var run = await SyncAsync();

        run.CoveredEmployees.ShouldBe(1);
        await _client.DidNotReceive().GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Is<IReadOnlyList<string>>(a => a.Contains("wangwu")), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        await _client.DidNotReceive().GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Is<IReadOnlyList<string>>(a => a.Contains("wangwu")), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        (await WithUnitOfWorkAsync(() => GetRequiredService<IPendingAccountRowRepository>().GetListAsync())).ShouldBeEmpty();
        (await LeavesAsync()).ShouldBeEmpty();
        var item = run.Items.Single(i => i.Type == SyncRunItemType.AccountNotMatched);
        item.WeComAccount.ShouldBe("wangwu");
        item.Message.ShouldContain("王五");
        item.Message.ShouldContain("花名册里没有");
    }

    [Fact]
    public async Task Ignored_account_is_not_reported()
    {
        await ConfigureAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var ignored = new UnboundAccount(Guid.NewGuid(), null, "wangwu", new[] { "王五" }, From, To, UnboundAccountReason.NotInRoster);
            ignored.Ignore();
            await GetRequiredService<IUnboundAccountRepository>().InsertAsync(ignored);
        });
        Members((AccountA, AttendanceTestData.EmployeeAName), ("wangwu", "王五"));

        var run = await SyncAsync();

        run.Items.ShouldNotContain(i => i.Type == SyncRunItemType.AccountNotMatched);
    }

    [Fact]
    public async Task Newly_bound_account_replays_staged_rows()
    {
        await ConfigureAsync();
        var d = new Employee(Guid.NewGuid(), null, "赵六");
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().InsertAsync(d));
        var file = await ImportPunchFileAsync("zhaoliu", "别名", (Jan(5), 8, "上班打卡"));
        (await WithUnitOfWorkAsync(() => GetRequiredService<IPendingAccountRowRepository>().GetListAsync())).ShouldNotBeEmpty();
        Members((AccountA, AttendanceTestData.EmployeeAName), ("zhaoliu", "赵六"));

        var run = await SyncAsync();

        (await WithUnitOfWorkAsync(() => GetRequiredService<IPendingAccountRowRepository>().GetListAsync())).ShouldBeEmpty();
        (await PunchesOfAsync(d.Id)).ShouldHaveSingleItem().ImportBatchId.ShouldBe(file.Id);
        run.CoveredEmployees.ShouldBe(2);
        await _client.Received().GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Is<IReadOnlyList<string>>(a => a.Contains("zhaoliu")), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        run.Items.ShouldNotContain(i => i.WeComAccount == "zhaoliu");
    }

    [Fact]
    public async Task Approvals_of_people_the_api_does_not_know_are_not_rechecked()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        Gone(AccountB);
        var submitted = new DateTime(2025, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        await WithUnitOfWorkAsync(async () =>
        {
            var leaves = GetRequiredService<ILeaveRequestRepository>();
            await leaves.InsertAsync(ApprovedLeave("OLD-B", B, Jan(6), submitted));
            await leaves.InsertAsync(ApprovedLeave("OLD-A", A, Jan(6), submitted));
        });
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new WeComApprovalLookup(null, 301025, "not found"));

        var run = await SyncAsync();

        await _client.DidNotReceive().GetApprovalAsync(Arg.Any<WeComConnection>(), "OLD-B", Arg.Any<CancellationToken>());
        await _client.Received().GetApprovalAsync(Arg.Any<WeComConnection>(), "OLD-A", Arg.Any<CancellationToken>());
        (await LeavesAsync()).Single(l => l.ExternalRecordId == "OLD-B").Status.ShouldBe(ImportedRequestStatus.Approved);
        run.Items.ShouldNotContain(i => i.Type == SyncRunItemType.ApprovalNotFound && i.ExternalKey == "OLD-B");
    }

    [Theory]
    // 通讯录一个人都没返回
    [InlineData(0)]
    // 上次在册 20 人，这次 15 人不见
    [InlineData(5)]
    public async Task Nobody_is_marked_when_contacts_look_implausible(int returned)
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        Punches(FullWeekOf(AccountA));
        await SyncAsync();
        var known = Enumerable.Range(0, 19).Select(i => $"u{i:00}").ToList();
        await WithUnitOfWorkAsync(() => GetRequiredService<IWeComMemberPresenceRepository>()
            .InsertManyAsync(known.Select(a => new WeComMemberPresence(Guid.NewGuid(), null, a, At(1, 0))).ToList()));
        Members(known.Take(returned).Select(a => (a, a)).ToArray());
        Punches();
        Gone(AccountA);

        var run = await SyncAsync();

        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        run.Items.ShouldContain(i => i.Type == SyncRunItemType.MemberListSuspicious);
        run.Items.ShouldNotContain(i => i.Type == SyncRunItemType.InferredLeaveChanged);
        (await EmployeeAsync(A)).Status.ShouldBe(EmployeeStatus.Active);
        (await PunchesOfAsync(A)).Count.ShouldBe(10);
        var presences = await WithUnitOfWorkAsync(() => GetRequiredService<IWeComMemberPresenceRepository>().GetAllAsync());
        presences.ShouldAllBe(p => p.MissingSinceUtc == null);
    }

    /// <summary>曾被标过推断离职、又被 HR 恢复在职的人：不再标，仍按在职核算。</summary>
    private Task ConfirmStillEmployedAsync(Guid employeeId) => WithUnitOfWorkAsync(async () =>
    {
        var employees = GetRequiredService<IEmployeeRepository>();
        var employee = await employees.GetAsync(employeeId);
        employee.TerminateByWeCom(From, From).ReopenEmployment();
        await employees.UpdateAsync(employee);
    });

    [Fact]
    public async Task Account_rejected_by_the_punch_api_is_left_from_the_day_of_detection_and_its_return_undoes_it()
    {
        await PrepareTwoPeopleAsync();
        var untilWednesday = FullWeekOf(AccountB).Where(p => p.CheckinTimeUtc < At(8, 0)).ToArray();
        Punches(FullWeekOf(AccountA).Concat(untilWednesday).ToArray());
        await SyncAsync();
        (await PunchesOfAsync(B)).Count.ShouldBe(6);

        // 通讯录里还有他，离职只看打卡接口
        Punches(FullWeekOf(AccountA));
        Gone(AccountB);
        DayReports((user, _) => user == AccountB);
        var marked = await SyncAsync();

        var b = await EmployeeAsync(B);
        (b.Status, b.LeaveDate, b.IsLeaveInferred).ShouldBe((EmployeeStatus.Left, Jan(15), true));
        marked.Items.Single(i => i.Type == SyncRunItemType.InferredLeaveChanged).EmployeeId.ShouldBe(B);
        marked.Items.ShouldNotContain(i => IsReportIssue(i));
        (await PunchesOfAsync(B)).Count.ShouldBe(6);
        var days = await DaysAsync(B);
        days.Where(d => d.Figures.AbsentMinutes > 0).Select(d => d.Date).OrderBy(d => d).ShouldBe(new[] { Jan(8), Jan(9) });

        (await SyncAsync()).Items.ShouldNotContain(i => i.Type == SyncRunItemType.InferredLeaveChanged);
        (await EmployeeAsync(B)).LeaveDate.ShouldBe(Jan(15));

        Gone();
        DayReports((_, _) => false);
        Punches(FullWeekOf(AccountA).Concat(FullWeekOf(AccountB)).ToArray());
        var restored = await SyncAsync();

        b = await EmployeeAsync(B);
        (b.Status, b.LeaveDate, b.IsLeaveInferred).ShouldBe((EmployeeStatus.Active, null, false));
        restored.Items.Single(i => i.Type == SyncRunItemType.InferredLeaveChanged).EmployeeId.ShouldBe(B);
        restored.CoveredEmployees.ShouldBe(2);
        (await PunchesOfAsync(B)).Count.ShouldBe(10);
    }

    [Fact]
    public async Task Account_outside_contacts_that_the_api_still_answers_stays_active_and_keeps_syncing()
    {
        await PrepareTwoPeopleAsync();
        Members((AccountA, AttendanceTestData.EmployeeAName));

        await SyncAsync();

        (await EmployeeAsync(B)).Status.ShouldBe(EmployeeStatus.Active);
        (await PunchesOfAsync(B)).Count.ShouldBe(10);
    }

    [Fact]
    public async Task Leaver_already_confirmed_keeps_the_leave_date_and_the_synced_cards()
    {
        await PrepareTwoPeopleAsync();
        await SyncAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var b = await employees.GetAsync(B);
            b.Terminate(To);
            await employees.UpdateAsync(b);
        });
        Punches(FullWeekOf(AccountA));
        DayReports((user, _) => user == AccountB);
        Gone(AccountB);

        var run = await SyncAsync();

        var after = await EmployeeAsync(B);
        (after.LeaveDate, after.IsLeaveInferred).ShouldBe((To, false));
        (await PunchesOfAsync(B)).Count.ShouldBe(10);
        run.Items.ShouldNotContain(i => IsReportIssue(i) || i.Type == SyncRunItemType.InferredLeaveChanged);
    }

    [Fact]
    public async Task Probe_failure_fails_the_sync_and_marks_nobody()
    {
        await PrepareTwoPeopleAsync();
        Punches(FullWeekOf(AccountA));
        _client.FindGoneAccountsAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<string>>(_ => throw new BusinessException(AttendanceErrorCodes.WeComRequestFailed).WithData("Detail", "checkin/getcheckindata 60020"));

        await Should.ThrowAsync<BusinessException>(() => SyncAsync());

        (await EmployeeAsync(B)).Status.ShouldBe(EmployeeStatus.Active);
        (await BatchesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Only_people_without_any_returned_row_are_queried_one_by_one()
    {
        await PrepareTwoPeopleAsync();
        Punches(FullWeekOf(AccountA));

        await SyncAsync();

        await _client.Received(1).FindGoneAccountsAsync(Arg.Any<WeComConnection>(), Arg.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { AccountB })), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        (await EmployeeAsync(B)).Status.ShouldBe(EmployeeStatus.Active);
    }

    [Fact]
    public async Task Approval_failure_keeps_punches_and_skips_recalculation()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(From, To, new[] { A }));
        Punches(FullWeekOf(AccountA));
        var failing = true;
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => failing
                ? throw new BusinessException(AttendanceErrorCodes.WeComRequestFailed).WithData("Detail", "oa/getapprovalinfo 45009 rate limit")
                : new List<string>());
        var id = await QueueAsync();

        await Should.ThrowAsync<BusinessException>(() => _runner.RunForPeriodAsync(id, From, To, From, To));

        var failed = await RunRecordAsync(id);
        failed.Status.ShouldBe(SyncRunStatus.Failed);
        failed.FailureReason.ShouldNotBeNull().ShouldContain("45009");
        (await BatchesAsync()).ShouldHaveSingleItem().Kind.ShouldBe(ImportKind.Punch);
        (await PunchesOfAsync(A)).Count.ShouldBe(10);
        (await RecalculationsAsync()).ShouldHaveSingleItem();
        (await FreshnessAsync()).ImportedSinceLastRun.ShouldBeTrue();

        failing = false;
        var retried = await SyncAsync();

        retried.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        retried.PunchesCreated.ShouldBe(0);
        (await PunchesOfAsync(A)).Count.ShouldBe(10);
        (await RecalculationsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Recalculation_refused_still_completes()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        var busy = new RecalculationRun(Guid.NewGuid(), null, From, To, new[] { B }, 5);
        await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().InsertAsync(busy));
        await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().TryMarkRunningAsync(busy.Id, At(14, 0)));
        Punches(FullWeekOf(AccountA));

        var run = await SyncAsync();

        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        run.FinishedAtUtc.ShouldNotBeNull();
        run.Items.ShouldContain(i => i.Type == SyncRunItemType.RecalculationSkipped);
        (await RecalculationsAsync()).ShouldHaveSingleItem().Id.ShouldBe(busy.Id);
        (await FreshnessAsync()).ImportedSinceLastRun.ShouldBeTrue();
    }

    [Fact]
    public async Task Cross_period_approval_recalculates_everyone_in_the_period_only()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        await AssignShiftAsync(A, B);
        Members((AccountA, AttendanceTestData.EmployeeAName), (AccountB, AttendanceTestData.EmployeeBName));
        Punches(FullWeekOf(AccountA).Concat(FullWeekOf(AccountB)).ToArray());
        // 周期是 1/5–1/9，这张假从 1/8 请到 1/12
        Approvals(Vacation("CROSS-A", AccountA, At(8, 1), At(12, 9)));

        await SyncAsync();

        var recalculation = (await RecalculationsAsync()).ShouldHaveSingleItem();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((From, To));
        recalculation.EmployeeIds.ShouldBe(new[] { A, B }, ignoreOrder: true);
        recalculation.FromEmployeeSync.ShouldBeFalse();
    }

    private static readonly DateOnly DecFrom = new(2025, 12, 1), DecTo = new(2025, 12, 31);

    /// <summary>开始同步日期放到相邻月份之前：日子全在它之前的单会被丢掉。</summary>
    private async Task ConfigureFromLastYearAsync()
    {
        await ConfigureAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComSyncFrom, "2025-01-01");
    }

    [Fact]
    public async Task Approval_wholly_before_the_sync_start_is_dropped_even_inside_the_range()
    {
        await ConfigureAsync();
        Approvals(Vacation("DEC-A", AccountA, new DateTime(2025, 12, 10, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 10, 9, 0, 0, DateTimeKind.Utc)));

        await SyncAsync();

        (await LeavesAsync()).ShouldBeEmpty();
    }

    private Task<PeriodFreshness> FreshnessOfAsync(string code, DateOnly from, DateOnly to) => WithUnitOfWorkAsync(() =>
        GetRequiredService<PeriodFreshnessChecker>().CheckAsync(new AttendancePeriod(Guid.NewGuid(), null, code, from, to)));

    /// <summary>12 月算过一次，1 月的周期也建好：两边的提示都从「已重算」开始。</summary>
    private async Task PrepareDecemberAsync()
    {
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, "2025-12", DecFrom, DecTo)));
        await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(DecFrom, DecTo, null));
    }

    [Fact]
    public async Task Approval_change_in_the_neighbouring_month_flags_that_period_and_clears_the_viewed_one()
    {
        await ConfigureFromLastYearAsync();
        await AssignShiftAsync(A);
        await PrepareDecemberAsync();
        Punches(FullWeekOf(AccountA));
        Approvals(Vacation("DEC-A", AccountA, new DateTime(2025, 12, 10, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 10, 9, 0, 0, DateTimeKind.Utc)));

        var run = await SyncAsync();

        (await LeavesAsync()).ShouldContain(l => l.ExternalRecordId == "DEC-A");
        (await FreshnessOfAsync("2025-12", DecFrom, DecTo)).ImportedSinceLastRun.ShouldBeTrue();
        (await FreshnessAsync()).ImportedSinceLastRun.ShouldBeFalse();
        run.Items.Single(i => i.Type == SyncRunItemType.OtherPeriodNeedsRecalculation).Message.ShouldContain("2025-12");
        (await RecalculationsAsync()).ShouldAllBe(r => r.DateFrom == DecFrom || r.DateFrom == From);

        await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(DecFrom, DecTo, null));
        (await FreshnessOfAsync("2025-12", DecFrom, DecTo)).ImportedSinceLastRun.ShouldBeFalse();

        // 再同步一次，那张单没有变化：不能把刚重算过的 12 月再标成需重算
        var second = await SyncAsync();

        (await FreshnessOfAsync("2025-12", DecFrom, DecTo)).ImportedSinceLastRun.ShouldBeFalse();
        second.Items.ShouldNotContain(i => i.Type == SyncRunItemType.OtherPeriodNeedsRecalculation);
    }

    private async Task<SyncRun> SyncApprovalsOnlyAsync()
    {
        var id = await QueueAsync();
        await _runner.RunForPeriodAsync(id, From, To, From, To, approvalsOnly: true);
        return await RunRecordAsync(id);
    }

    private async Task<int> RecalculationsOfAsync(DateOnly from) => (await RecalculationsAsync()).Count(r => r.DateFrom == from);

    [Fact]
    public async Task Approvals_only_sync_writes_the_periods_own_approvals_and_recalculates_only_after_a_change()
    {
        await ConfigureFromLastYearAsync();
        await AssignShiftAsync(A);
        await PrepareDecemberAsync();
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, "2026-01", From, To)));
        await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(From, To, null));
        Punches(FullWeekOf(AccountA));
        Approvals(Vacation("JAN-A", AccountA, At(6, 2), At(6, 4)),
            Vacation("DEC-A", AccountA, new DateTime(2025, 12, 10, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 10, 9, 0, 0, DateTimeKind.Utc)));

        var run = await SyncApprovalsOnlyAsync();

        await _client.DidNotReceive().GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        await _client.DidNotReceive().GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        (await PunchesOfAsync(A)).ShouldBeEmpty();
        // 日子在 12 月的单归 12 月自己的同步写，这里不写也不重算 12 月
        (await LeavesAsync()).Select(l => l.ExternalRecordId).ShouldBe(new[] { "JAN-A" });
        (run.Status, run.ApprovalsCreated).ShouldBe((SyncRunStatus.Succeeded, 1));
        (await RecalculationsOfAsync(From)).ShouldBe(2);
        (await RecalculationsOfAsync(DecFrom)).ShouldBe(1);

        // 再同步一次，假勤没有变化：不重算
        await SyncApprovalsOnlyAsync();
        (await RecalculationsOfAsync(From)).ShouldBe(2);
    }

    [Fact]
    public async Task Approvals_only_sync_recalculates_a_change_another_sync_wrote_into_the_period()
    {
        await ConfigureAsync();
        await AssignShiftAsync(A);
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, "2026-01", From, To)));
        Punches(FullWeekOf(AccountA));
        Approvals(Vacation("JAN-A", AccountA, At(6, 2), At(6, 4)));
        // 整周期同步写入并重算后，又有一次导入落进本周期而没有重算（比如相邻周期的同步写进来的单）
        await SyncAsync();
        await ImportPunchFileAsync(AccountA, AttendanceTestData.EmployeeAName, (Jan(7), 8, "上班打卡"));
        var before = await RecalculationsOfAsync(From);

        await SyncApprovalsOnlyAsync();

        (await RecalculationsOfAsync(From)).ShouldBe(before + 1);
    }

    [Fact]
    public async Task Unchanged_neighbouring_approval_does_not_flag_that_period_when_the_viewed_month_changed()
    {
        await ConfigureFromLastYearAsync();
        await AssignShiftAsync(A);
        var december = Vacation("DEC-A", AccountA, new DateTime(2025, 12, 10, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 10, 9, 0, 0, DateTimeKind.Utc));
        Approvals(december);
        await SyncAsync();
        await PrepareDecemberAsync();

        Approvals(december, Vacation("JAN-A", AccountA, At(6, 2), At(6, 4)));
        var run = await SyncAsync();

        run.ApprovalsCreated.ShouldBe(1);
        (await FreshnessOfAsync("2025-12", DecFrom, DecTo)).ImportedSinceLastRun.ShouldBeFalse();
        (await BatchesAsync()).Where(b => b.Kind == ImportKind.Leave).Last(b => b.Created == 1 && b.FileName.Contains("2026-02-28")).DataFrom.ShouldBe(From);
    }

    [Fact]
    public async Task Punch_range_and_data_end_stay_on_the_period_when_approvals_reach_further()
    {
        await ConfigureFromLastYearAsync();
        Approvals(Vacation("DEC-A", AccountA, new DateTime(2025, 12, 10, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 10, 9, 0, 0, DateTimeKind.Utc)));

        await SyncAsync();

        (await PunchDataEndAsync()).ShouldBe(To);
        var batches = await BatchesAsync();
        var punch = batches.Single(b => b.Kind == ImportKind.Punch);
        (punch.DataFrom, punch.DataTo).ShouldBe((From, To));
        var leave = batches.Single(b => b.Kind == ImportKind.Leave);
        (leave.DataFrom, leave.DataTo).ShouldBe((new DateOnly(2025, 12, 10), To));
        await _client.Received().GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), new DateTime(2026, 1, 4, 16, 0, 0, DateTimeKind.Utc), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    /// <summary>上海时区 12 月 1 日零点。</summary>
    private static readonly DateTime DecemberStartUtc = new(2025, 11, 30, 16, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Approval_range_comes_from_the_setting()
    {
        await ConfigureFromLastYearAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComApprovalMonthsAround, "0");
        Approvals(Vacation("DEC-A", AccountA, new DateTime(2025, 12, 10, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 10, 9, 0, 0, DateTimeKind.Utc)));

        await SyncAsync();

        (await LeavesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Only_changes_that_affect_results_flag_the_neighbouring_period()
    {
        await ConfigureFromLastYearAsync();
        await BindAsync(B, AccountB);
        await AssignShiftAsync(A);
        Members((AccountA, AttendanceTestData.EmployeeAName), (AccountB, AttendanceTestData.EmployeeBName));
        var approved = Vacation("DEC-A", AccountA, new DateTime(2025, 12, 10, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 10, 9, 0, 0, DateTimeKind.Utc));
        Approvals(approved);
        await SyncAsync();
        await PrepareDecemberAsync();

        var commented = approved with { Extras = new WeComApprovalExtras([], [], [], [new WeComApprovalComment(AccountB, At(2, 0), "收到", 0)]) };
        var pending = Vacation("DEC-P", AccountA, new DateTime(2025, 12, 11, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 11, 9, 0, 0, DateTimeKind.Utc)) with { Status = 1 };
        Approvals(commented, pending);
        var quiet = await SyncAsync();

        (quiet.ApprovalsCreated, quiet.ApprovalsUpdated).ShouldBe((1, 1));
        quiet.Items.ShouldNotContain(i => i.Type == SyncRunItemType.OtherPeriodNeedsRecalculation);
        (await FreshnessOfAsync("2025-12", DecFrom, DecTo)).ImportedSinceLastRun.ShouldBeFalse();

        var fresh = Vacation("DEC-N", AccountA, new DateTime(2025, 12, 12, 1, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 12, 9, 0, 0, DateTimeKind.Utc));
        Approvals(commented, pending, fresh);
        var flagged = await SyncAsync();

        flagged.Items.ShouldContain(i => i.Type == SyncRunItemType.OtherPeriodNeedsRecalculation);
        (await FreshnessOfAsync("2025-12", DecFrom, DecTo)).ImportedSinceLastRun.ShouldBeTrue();
        // 这条提示是待办，不是同步出了异常
        flagged.Status.ShouldBe(SyncRunStatus.Succeeded);
    }

    [Fact]
    public async Task Closed_neighbour_is_not_flagged_by_a_leave_reaching_into_it()
    {
        await ConfigureFromLastYearAsync();
        await AssignShiftAsync(A);
        await PrepareDecemberAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var periods = GetRequiredService<IAttendancePeriodRepository>();
            var december = await periods.FindByCodeAsync("2025-12");
            december!.Close(null, At(14, 0), 480);
            await periods.UpdateAsync(december);
        });
        Approvals(Vacation("CROSS-A", AccountA, new DateTime(2025, 12, 28, 1, 0, 0, DateTimeKind.Utc), At(6, 9)));

        var run = await SyncAsync();

        (await LeavesAsync()).ShouldContain(l => l.ExternalRecordId == "CROSS-A");
        run.Items.ShouldNotContain(i => i.Type == SyncRunItemType.OtherPeriodNeedsRecalculation);
        var closed = new AttendancePeriod(Guid.NewGuid(), null, "2025-12", DecFrom, DecTo);
        closed.Close(null, At(14, 0), 480);
        (await WithUnitOfWorkAsync(() => GetRequiredService<PeriodFreshnessChecker>().CheckAsync(closed))).ImportedSinceLastRun.ShouldBeFalse();
    }

    [Fact]
    public async Task Approvals_are_listed_from_the_range_start_to_now()
    {
        await ConfigureAsync();

        await SyncAsync();

        await _client.Received().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), DecemberStartUtc, Arg.Any<DateTime>(), 1, null, Arg.Any<CancellationToken>());
        await _client.DidNotReceive().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Is<DateTime>(t => t < DecemberStartUtc), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _client.DidNotReceive().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Is<DateTime>(t => t > At(15, 1)), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    // 提交晚于列表终点（12/31 之后），但日子在假勤范围内：列表列不到，要靠复查
    [InlineData(1)]
    // 提交早于列表起点
    [InlineData(-40)]
    public async Task Existing_approval_outside_the_list_window_is_rechecked(int submittedDaysAfterRangeEnd)
    {
        await ConfigureFromLastYearAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComApprovalMonthsAround, "0");
        var submitted = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(submittedDaysAfterRangeEnd);
        await WithUnitOfWorkAsync(async () =>
        {
            var leaves = GetRequiredService<ILeaveRequestRepository>();
            await leaves.InsertAsync(ApprovedLeave("KEEP", A, new DateOnly(2025, 12, 5), submitted));
            // 日子在范围外：查了也写不进去
            await leaves.InsertAsync(ApprovedLeave("FAR", A, new DateOnly(2026, 1, 12), submitted));
        });
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<string>());
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new WeComApprovalLookup(null, 301025, "not found"));
        var id = await QueueAsync();

        await _runner.RunForPeriodAsync(id, DecFrom, DecTo, DecFrom, DecTo);

        await _client.Received().GetApprovalAsync(Arg.Any<WeComConnection>(), "KEEP", Arg.Any<CancellationToken>());
        await _client.DidNotReceive().GetApprovalAsync(Arg.Any<WeComConnection>(), "FAR", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unrecognized_approval_is_listed_in_every_period_run()
    {
        await ConfigureAsync();
        Approvals(new WeComApproval("ODD-A", 5, AccountA, At(1, 1), At(1, 2), new WeComVacation("事假", new WeComDateRange("hour", At(6, 2), At(6, 4), 7200)), null, null));

        var first = await SyncAsync();
        var second = await SyncAsync();

        first.Items.ShouldContain(i => i.Type == SyncRunItemType.UnrecognizedApproval && i.Message.Contains("ODD-A"));
        second.Items.ShouldContain(i => i.Type == SyncRunItemType.UnrecognizedApproval && i.Message.Contains("ODD-A"));
    }

    [Fact]
    public async Task Watermarks_stay_put()
    {
        await ConfigureAsync();
        var watermark = new DateTime(2026, 1, 14, 2, 0, 0, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, watermark);
        await settings.SetGlobalAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc, watermark);

        await SyncAsync();

        var provider = GetRequiredService<ISettingProvider>();
        (await provider.GetOrNullAsync(AttendanceSettings.WeComPunchSyncedUntilUtc)).ShouldBe(watermark);
        (await provider.GetOrNullAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc)).ShouldBe(watermark);
    }

    [Fact]
    public async Task Run_abandoned_by_a_crash_is_failed_and_queued_is_left_alone()
    {
        await ConfigureAsync();
        var running = new SyncRun(Guid.NewGuid(), null, SyncSource.WeComAttendance, SyncTrigger.Manual, SyncMode.Apply, null, At(14, 0));
        await WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().InsertAsync(running));
        var queued = await QueueAsync();

        await _runner.RunForPeriodAsync(queued, From, To, From, To);

        (await RunRecordAsync(running.Id)).Status.ShouldBe(SyncRunStatus.Failed);
        (await RunRecordAsync(queued)).Status.ShouldBe(SyncRunStatus.PartiallySucceeded);

        // 作业重试时这条记录已不是排队中：不再请求企微
        var failed = await QueueAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var runs = GetRequiredService<ISyncRunRepository>();
            var run = await runs.GetAsync(failed, includeDetails: true);
            run.Fail(At(14, 1), "上次失败");
            await runs.UpdateAsync(run);
        });
        _client.ClearReceivedCalls();

        var returned = await _runner.RunForPeriodAsync(failed, From, To, From, To);

        returned.Status.ShouldBe(SyncRunStatus.Failed);
        returned.FailureReason.ShouldBe("上次失败");
        await _client.DidNotReceive().GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Lock_held_by_another_sync_fails_the_queued_run()
    {
        await ConfigureAsync();
        var id = await QueueAsync();

        await using (await GetRequiredService<IAbpDistributedLock>().TryAcquireAsync(WeComAttendanceSyncRunner.LockName(null)))
        {
            var returned = await _runner.RunForPeriodAsync(id, From, To, From, To);
            returned.Status.ShouldBe(SyncRunStatus.Failed);
        }

        (await RunRecordAsync(id)).FailureReason.ShouldNotBeNull().ShouldContain("已有同步在跑");
        await _client.DidNotReceive().GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>());
    }

    private Task ScheduleLastDayAsync(Guid employeeId, DateOnly date, DateTime windowEndUtc)
        => WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeDayScheduleRepository>().InsertAsync(new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, date,
            new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), Guid.NewGuid(), AssignmentSource.Manual, ScheduleDecidedBy.Pattern, windowEndUtc.AddHours(-12), windowEndUtc))));

    /// <summary>窗口与期望终点都写成距 1 月 9 日 00:00Z 的小时数；上海的次日零点是 16。</summary>
    [Theory]
    // 两人都是白班，窗口在当晚 21:30、17:30 结束：当晚更晚的卡也要拉到
    [InlineData(13.5d, 9.5d, 16d)]
    // 一人夜班到次日 09:00，取较晚的窗口
    [InlineData(13.5d, 25d, 25d)]
    [InlineData(25d, 13.5d, 25d)]
    // 没有排班
    [InlineData(null, null, 16d)]
    public async Task Punch_window_ends_at_the_last_scheduled_window_or_now_when_cut_by_today(double? windowA, double? windowB, double expected)
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        Members((AccountA, AttendanceTestData.EmployeeAName), (AccountB, AttendanceTestData.EmployeeBName));
        if (windowA is { } a) await ScheduleLastDayAsync(A, To, At(9, a));
        if (windowB is { } b) await ScheduleLastDayAsync(B, To, At(9, b));

        await SyncAsync();

        await _client.Received(1).GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), new DateTime(2026, 1, 4, 16, 0, 0, DateTimeKind.Utc), At(9, expected), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Punch_window_is_capped_at_now()
    {
        await ConfigureAsync();
        await ScheduleLastDayAsync(A, Jan(14), At(15, 6));

        await SyncAsync(to: Jan(14));

        await _client.Received(1).GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Is<DateTime>(t => t >= At(15, 0) && t < At(15, 1)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Punch_window_stops_at_now_when_the_period_is_cut_by_today()
    {
        await ConfigureAsync();
        await ScheduleLastDayAsync(A, Jan(15), At(15, 6));

        // 周期到月底、今天才 15 号：后面的日子还没发生
        await SyncAsync(to: Jan(15), periodTo: Jan(31));

        await _client.Received(1).GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Is<DateTime>(t => t >= At(15, 0) && t < At(15, 1)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Earlier_sync_does_not_count_as_a_file_when_none_was_imported()
    {
        await ConfigureAsync();

        await SyncAsync();
        var second = await SyncAsync();

        (await PunchDataEndAsync()).ShouldBe(To);
        second.Items.Single(i => i.Type == SyncRunItemType.NeedsFileUpload).Message.ShouldContain("没有导入过打卡文件，当前按旷工核算");
    }

    [Fact]
    public async Task File_end_ignores_a_later_sync()
    {
        await ConfigureAsync();
        await BindAsync(B, AccountB);
        await ConfirmStillEmployedAsync(B);
        Gone(AccountB);
        var fileEnd = new DateOnly(2025, 12, 31);
        await ImportPunchFileAsync(AccountB, AttendanceTestData.EmployeeBName, (fileEnd, 8, "上班打卡"));

        await SyncAsync();
        var second = await SyncAsync();

        (await PunchDataEndAsync()).ShouldBe(To);
        var message = second.Items.Single(i => i.Type == SyncRunItemType.NeedsFileUpload).Message;
        message.ShouldContain("文件打卡到 2025-12-31");
        message.ShouldNotContain("2026-01-09");
    }

    [Fact]
    public async Task No_one_covered_writes_no_batch_and_does_not_recalculate()
    {
        await ConfigureAsync();
        await ConfirmStillEmployedAsync(A);
        Gone(AccountA);
        Members(("wangwu", "王五"));

        var run = await SyncAsync();

        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        run.CoveredEmployees.ShouldBe(0);
        (await BatchesAsync()).ShouldBeEmpty();
        (await PunchDataEndAsync()).ShouldBeNull();
        (await RecalculationsAsync()).ShouldBeEmpty();
    }
}
