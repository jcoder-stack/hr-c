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
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settings;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DistributedLocking;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComAttendanceSyncRunnerTests : AttendanceEntityFrameworkCoreTestBase
{
    // 测试时钟停在 2026-01-15 00:00Z（上海 08:00），每读一次前进 1 毫秒
    private static readonly DateTime PreviousSync = new(2026, 1, 14, 2, 0, 0, DateTimeKind.Utc);

    private readonly WeComAttendanceSyncRunner _runner;
    private readonly IWeComClient _client;

    public WeComAttendanceSyncRunnerTests()
    {
        _runner = GetRequiredService<WeComAttendanceSyncRunner>();
        _client = GetRequiredService<IWeComClient>();
    }

    private async Task ConfigureWeComAsync()
    {
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComCorpId, "corp");
        await settings.SetGlobalAsync(AttendanceSettings.WeComAppSecret, "secret");
        await settings.SetGlobalAsync(AttendanceSettings.WeComSyncFrom, "2026-01-01");
    }

    private static WeComPunch Punch(string account, int hour)
        => new(account, 1, "白班", "上班打卡", "", new DateTime(2026, 1, 14, hour, 55, 0, DateTimeKind.Utc), new DateTime(2026, 1, 14, hour + 1, 0, 0, DateTimeKind.Utc));

    private void Gone(params string[] accounts)
        => _client.FindGoneAccountsAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<IReadOnlyList<string>>(1).Where(accounts.Contains).ToList());

    private void NoApprovals()
        => _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<string>());

    private static DateTime At(int day, int hour) => new(2026, 1, day, hour, 0, 0, DateTimeKind.Utc);

    private static WeComApproval Approval(string spNo, string applicant, WeComVacation? vacation = null, WeComAttendanceControl? control = null, WeComPunchCorrection? correction = null)
        => new(spNo, 2, applicant, At(10, 1), At(10, 2), vacation, control, correction);

    /// <summary>四类各一张：u001 未绑定的那张请假进暂存，其余都是张三的。</summary>
    private void FourKindsOfApprovals()
    {
        var bySpNo = new Dictionary<string, WeComApproval>
        {
            ["L1"] = Approval("L1", AttendanceTestData.EmployeeAWeComId, vacation: new WeComVacation("事假", new WeComDateRange("hour", At(13, 2), At(13, 4), 7200))),
            ["L2"] = Approval("L2", "u001", vacation: new WeComVacation("事假", new WeComDateRange("hour", At(13, 2), At(13, 4), 7200))),
            ["M1"] = Approval("M1", AttendanceTestData.EmployeeAWeComId, correction: new WeComPunchCorrection("上班", At(12, 1))),
            ["T1"] = Approval("T1", AttendanceTestData.EmployeeAWeComId, control: new WeComAttendanceControl(3, new WeComDateRange("halfday", At(8, 0), At(8, 10), 86400))),
            ["O1"] = Approval("O1", AttendanceTestData.EmployeeAWeComId, control: new WeComAttendanceControl(4, new WeComDateRange("hour", At(9, 6), At(9, 8), 7200)))
        };
        var byType = new Dictionary<int, List<string>> { [1] = new() { "L1", "L2" }, [2] = new() { "M1" }, [3] = new() { "T1" }, [4] = new() { "O1" } };
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => byType[call.ArgAt<int>(3)]);
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new WeComApprovalLookup(bySpNo[call.ArgAt<string>(1)], 0, null));
    }

    private Task<SyncRun> RunRecordAsync(Guid id) => WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetAsync(id, includeDetails: true));

    private static DateOnly Jan(int day) => new(2026, 1, day);

    private async Task<List<RecalculationRun>> CompleteRecalculationsAsync()
        => await WithUnitOfWorkAsync(async () =>
        {
            var repository = GetRequiredService<IRecalculationRunRepository>();
            var runs = await repository.GetListAsync();
            foreach (var run in runs.Where(r => r.Status is RecalculationRunStatus.Queued or RecalculationRunStatus.Running)) run.Complete(At(15, 0));
            await repository.UpdateManyAsync(runs);
            return runs;
        });

    /// <summary>定时同步，查询从 fromUtc 起；日报只有 u002 的，别人的卡都不写入核算。</summary>
    private async Task<List<WeComUnwrittenPunch>> SyncWithoutReportsAsync(DateTime fromUtc, params WeComPunch[] punches)
    {
        await ConfigureWeComAsync();
        NoApprovals();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, fromUtc.AddDays(1).ToString("O", CultureInfo.InvariantCulture));
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName), new("u001", "测试一"), new("u002", "测试二") });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(punches.ToList());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<WeComDayRule>)WeComDayRuleStubs.EveryDay(call).Where(r => r.UserId == "u002").ToList());

        await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null);

        return await WithUnitOfWorkAsync(() => GetRequiredService<IWeComUnwrittenPunchRepository>().GetListAsync());
    }

    /// <summary>定时同步从水位往前 1 天的当下时刻起查，首日只查到半天：查到的按时刻替换，没查到的上午不动。</summary>
    [Fact]
    public async Task Scheduled_sync_replaces_the_first_day_only_from_the_query_start()
    {
        WeComUnwrittenPunch Old(int hour) => new(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, Jan(12), At(12, hour), Guid.NewGuid());
        var (morning, stale) = (Old(0), Old(4));
        await WithUnitOfWorkAsync(() => GetRequiredService<IWeComUnwrittenPunchRepository>().InsertManyAsync(new[] { morning, stale }));

        // 当地 10:30 起查，18:00 有卡
        var rows = await SyncWithoutReportsAsync(At(12, 2).AddMinutes(30), Punch(AttendanceTestData.EmployeeAWeComId, 0) with { CheckinTimeUtc = At(12, 10) });

        rows.Select(r => (r.Date, r.PunchTimeUtc)).ShouldBe(new[] { (Jan(12), At(12, 0)), (Jan(12), At(12, 10)) }, ignoreOrder: true);
        rows.Single(r => r.PunchTimeUtc == At(12, 0)).Id.ShouldBe(morning.Id);
    }

    /// <summary>窗口起点不是整分钟：起点那一分钟里的卡截断后早于起点，也要存下，重复同步不多出行。</summary>
    [Fact]
    public async Task Card_in_the_minute_the_query_starts_is_stored_once()
    {
        var start = At(12, 2).AddMinutes(30).AddSeconds(20);
        var punch = Punch(AttendanceTestData.EmployeeAWeComId, 0) with { CheckinTimeUtc = start.AddSeconds(10) };

        await SyncWithoutReportsAsync(start, punch);
        var rows = await SyncWithoutReportsAsync(start, punch);

        rows.ShouldHaveSingleItem().PunchTimeUtc.ShouldBe(At(12, 2).AddMinutes(30));
    }

    [Fact]
    public async Task Unwritten_cards_in_one_minute_are_stored_as_one()
    {
        var punch = Punch(AttendanceTestData.EmployeeAWeComId, 1);

        var rows = await SyncWithoutReportsAsync(At(12, 4), punch, punch with { CheckinType = "下班打卡" }, punch with { CheckinTimeUtc = punch.CheckinTimeUtc.AddSeconds(20) });

        rows.ShouldHaveSingleItem().PunchTimeUtc.ShouldBe(At(14, 1).AddMinutes(55));
    }

    [Fact]
    public async Task Unwritten_cards_of_accounts_without_an_employee_are_not_stored()
    {
        var rows = await SyncWithoutReportsAsync(At(12, 4), Punch(AttendanceTestData.EmployeeAWeComId, 0), Punch("u001", 0));

        rows.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task Full_sync_imports_all_kinds_recalculates_everyone_for_the_synced_days_and_a_repeat_changes_nothing()
    {
        await ConfigureWeComAsync();
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName), new("u001", "测试一") });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch> { Punch(AttendanceTestData.EmployeeAWeComId, 0), Punch("u001", 0) });
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        FourKindsOfApprovals();

        var first = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);

        first.Status.ShouldBe(SyncRunStatus.Succeeded);
        (first.PunchesCreated, first.PunchesStaged).ShouldBe((1, 1));
        (first.ApprovalsCreated, first.ApprovalsUpdated, first.ApprovalsRevoked, first.ApprovalsStaged).ShouldBe((4, 0, 0, 1));
        var batches = await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().GetListAsync());
        batches.Select(b => b.Kind).OrderBy(k => k)
            .ShouldBe(new[] { ImportKind.Punch, ImportKind.Leave, ImportKind.Outing, ImportKind.BusinessTrip, ImportKind.Makeup }.OrderBy(k => k));
        batches.ShouldAllBe(b => b.Origin == ImportBatchOrigin.Sync && b.SyncRunId == first.Id);
        (await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync())).ShouldHaveSingleItem().ExternalRecordId.ShouldBe("L1");
        (await WithUnitOfWorkAsync(() => GetRequiredService<IPendingAccountRowRepository>().GetListAsync())).ShouldNotBeEmpty();
        var settings = GetRequiredService<ISettingProvider>();
        (await settings.GetOrNullAsync(AttendanceSettings.WeComPunchSyncedUntilUtc)).ShouldNotBeNull();
        DateTime.Parse((await settings.GetOrNullAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc))!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)
            .ShouldBe(first.StartedAtUtc);
        // 首次同步从 SyncFrom 起全员算到今天；有变化的日子（01-08 ～ 01-14）都在里面，不再按人单算
        var recalculation = (await CompleteRecalculationsAsync()).ShouldHaveSingleItem();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((Jan(1), Jan(15)));
        recalculation.EmployeeIds.ShouldContain(AttendanceTestData.EmployeeAId);
        recalculation.EmployeeIds.ShouldContain(AttendanceTestData.EmployeeBId);

        var second = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);

        (second.PunchesCreated, second.ApprovalsCreated, second.ApprovalsUpdated, second.ApprovalsRevoked).ShouldBe((0, 0, 0, 0));
        // 没有任何变化，仍全员补算「水位往前 1 天」到今天：缺勤的人、窗口刚关闭的日子靠这一段算出来
        var repeat = (await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetListAsync()))
            .Where(r => r.Id != recalculation.Id).ShouldHaveSingleItem();
        (repeat.DateFrom, repeat.DateTo).ShouldBe((Jan(14), Jan(15)));
        repeat.EmployeeIds.ShouldContain(AttendanceTestData.EmployeeBId);
    }

    [Fact]
    public async Task Per_person_sync_recalculates_only_that_person_for_the_changed_days_and_keeps_the_watermarks()
    {
        await ConfigureWeComAsync();
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        await settings.SetGlobalAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc, PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName), new("u001", "测试一") });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch> { Punch(AttendanceTestData.EmployeeAWeComId, 0) });
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        NoApprovals();

        await _runner.RunAsync(SyncTrigger.Manual, null, new[] { AttendanceTestData.EmployeeAId }, null, null);

        var recalculation = (await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetListAsync())).ShouldHaveSingleItem();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((Jan(14), Jan(14)));
        recalculation.EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
        var provider = GetRequiredService<ISettingProvider>();
        (await provider.GetOrNullAsync(AttendanceSettings.WeComPunchSyncedUntilUtc)).ShouldBe(PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        (await provider.GetOrNullAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc)).ShouldBe(PreviousSync.ToString("O", CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Two_whole_syncs_mark_a_leaver_once_with_one_date()
    {
        await ConfigureWeComAsync();
        NoApprovals();
        Gone(AttendanceTestData.EmployeeAWeComId);
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName) });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);

        var first = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Manual, null, null, Jan(1), Jan(5))).Id);
        var second = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);

        first.Items.Count(i => i.Type == SyncRunItemType.InferredLeaveChanged).ShouldBe(1);
        second.Items.ShouldNotContain(i => i.Type == SyncRunItemType.InferredLeaveChanged);
        (await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().GetAsync(AttendanceTestData.EmployeeAId))).LeaveDate.ShouldBe(Jan(15));
    }

    [Fact]
    public async Task A_manual_date_range_picks_up_approvals_submitted_after_it_and_keeps_only_its_days()
    {
        await ConfigureWeComAsync();
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName) });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        var bySpNo = new Dictionary<string, WeComApproval>
        {
            ["IN"] = Approval("IN", AttendanceTestData.EmployeeAWeComId, vacation: new WeComVacation("事假", new WeComDateRange("hour", At(13, 2), At(13, 4), 7200))),
            ["OUT"] = Approval("OUT", AttendanceTestData.EmployeeAWeComId, vacation: new WeComVacation("事假", new WeComDateRange("hour", At(20, 2), At(20, 4), 7200)))
        };
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(3) == 1 ? new List<string> { "IN", "OUT" } : new List<string>());
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new WeComApprovalLookup(bySpNo[call.ArgAt<string>(1)], 0, null));

        await _runner.RunAsync(SyncTrigger.Manual, null, null, Jan(13), Jan(14));

        // 审批按提交时间列：补拉一段日子时也要列到现在，范围结束后才补交的单才拉得到
        await _client.Received().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(),
            Arg.Is<DateTime>(t => t > At(15, 0)), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        var leaves = await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync());
        leaves.Select(l => l.ExternalRecordId).ShouldBe(new[] { "IN" });
    }

    [Fact]
    public async Task An_older_approval_that_wecom_no_longer_finds_is_reported_once()
    {
        await ConfigureWeComAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        // 提交在列表窗口（现在往前 31 天，且不早于 SyncFrom 前 31 天）之前、仍是已通过的单子
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(
            Leave("OLD1", AttendanceTestData.EmployeeAId, new DateOnly(2026, 1, 5), new DateTime(2025, 10, 1, 0, 0, 0, DateTimeKind.Utc))));
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName) });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        NoApprovals();
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), "OLD1", Arg.Any<CancellationToken>())
            .Returns(new WeComApprovalLookup(null, 301025, "no data"));

        var first = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);
        var second = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);

        var item = first.Items.ShouldHaveSingleItem();
        (item.Type, item.ExternalKey, item.WeComAccount, item.EmployeeId)
            .ShouldBe((SyncRunItemType.ApprovalNotFound, "OLD1", AttendanceTestData.EmployeeAWeComId, (Guid?)AttendanceTestData.EmployeeAId));
        first.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        second.Items.ShouldBeEmpty();
        await _client.Received(2).GetApprovalAsync(Arg.Any<WeComConnection>(), "OLD1", Arg.Any<CancellationToken>());
        (await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync())).ShouldHaveSingleItem().Status.ShouldBe(ImportedRequestStatus.Approved);
    }

    [Fact]
    public async Task Approvals_of_a_member_gone_from_wecom_are_not_rechecked()
    {
        await ConfigureWeComAsync();
        Gone(AttendanceTestData.EmployeeAWeComId);
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(
            Leave("OLD1", AttendanceTestData.EmployeeAId, new DateOnly(2026, 1, 5), new DateTime(2025, 10, 1, 0, 0, 0, DateTimeKind.Utc))));
        // 员工 A 已从企微删除
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new("u001", "测试一") });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        NoApprovals();

        var run = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);

        run.Items.ShouldNotContain(i => i.Type == SyncRunItemType.ApprovalNotFound);
        await _client.DidNotReceive().GetApprovalAsync(Arg.Any<WeComConnection>(), "OLD1", Arg.Any<CancellationToken>());
    }

    [Theory]
    // 系统繁忙、频率限制：整次失败，留给下次重试
    [InlineData(-1, true)]
    [InlineData(45009, true)]
    // 单子确实查不到
    [InlineData(301025, false)]
    public async Task A_transient_lookup_error_fails_the_run_instead_of_reporting_the_approval_missing(int errCode, bool transient)
    {
        await ConfigureWeComAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(
            Leave("OLD1", AttendanceTestData.EmployeeAId, new DateOnly(2026, 1, 5), new DateTime(2025, 10, 1, 0, 0, 0, DateTimeKind.Utc))));
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName) });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        NoApprovals();
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), "OLD1", Arg.Any<CancellationToken>())
            .Returns(new WeComApprovalLookup(null, errCode, "err"));

        if (transient)
        {
            var error = await Should.ThrowAsync<BusinessException>(() => _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null));
            error.Code.ShouldBe(AttendanceErrorCodes.WeComRequestFailed);
        }
        else
        {
            await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null);
        }

        var run = (await WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().FindLatestAsync(SyncSource.WeComAttendance, null, null)))!;
        run.Status.ShouldBe(transient ? SyncRunStatus.Failed : SyncRunStatus.PartiallySucceeded);
        run.Items.Count(i => i.Type == SyncRunItemType.ApprovalNotFound).ShouldBe(transient ? 0 : 1);
    }

    [Fact]
    public async Task Mapped_approval_text_is_written_unmapped_values_are_kept_and_departed_approvers_get_their_employee_name()
    {
        await ConfigureWeComAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComApprovalFields,
            ApprovalFieldMap.Normalize(null, null, ["Text-1"], null, null, null, null).Serialize());
        // 先由 Excel 导入过的外出单；审批人 u900 已离开通讯录，但仍绑定在李四名下，抄送人 u901 什么都查不到
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var li = await employees.GetAsync(AttendanceTestData.EmployeeBId);
            li.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "u900");
            await employees.UpdateAsync(li);
            var outing = new OutingRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "O1", null);
            outing.SetDetails(Jan(9), Jan(9), At(9, 6), At(9, 8), "客户现场", "2小时", 2, DurationUnit.Hours);
            outing.SetApprovalInfo(At(10, 1), At(10, 2), "Excel 里的事由", null);
            await GetRequiredService<IOutingRequestRepository>().InsertAsync(outing);
        });
        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName) });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        var extras = new WeComApprovalExtras(
            [new("Text-1", "Text", "外出事由", "拜访客户"), new("Text-2", "Text", "外出地点", "接口里的地点")],
            [new("u900", 2, "同意", At(10, 2))], ["u901"], []);
        var approval = Approval("O1", AttendanceTestData.EmployeeAWeComId, control: new WeComAttendanceControl(4, new WeComDateRange("hour", At(9, 6), At(9, 8), 7200))) with { Extras = extras };
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(3) == 4 ? new List<string> { "O1" } : new List<string>());
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), "O1", Arg.Any<CancellationToken>()).Returns(new WeComApprovalLookup(approval, 0, null));

        var run = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);

        run.ApprovalsUpdated.ShouldBe(1);
        var stored = (await WithUnitOfWorkAsync(() => GetRequiredService<IOutingRequestRepository>().GetListAsync())).ShouldHaveSingleItem();
        stored.Reason.ShouldBe("拜访客户");
        stored.Location.ShouldBe("客户现场");
        stored.ApprovalComment!.ShouldContain(AttendanceTestData.EmployeeBName);
        stored.ApprovalComment!.ShouldContain("u901");
    }

    private static LeaveRequest Leave(string spNo, Guid employeeId, DateOnly date, DateTime submittedUtc, ImportedRequestStatus status = ImportedRequestStatus.Approved)
    {
        var leave = new LeaveRequest(Guid.NewGuid(), null, employeeId, spNo, null);
        leave.SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, date, date, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1, DurationUnit.Days);
        leave.SetApprovalInfo(submittedUtc, submittedUtc, null, null);
        leave.SetStatus(status);
        return leave;
    }

    [Fact]
    public async Task Full_sync_imports_punches_as_a_sync_batch_and_reports_a_deleted_member()
    {
        await ConfigureWeComAsync();
        // 上一次同步：张三（zhangsan）还在通讯录里；李四这次绑定 u002，u001 尚未绑定任何员工
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<IWeComMemberPresenceRepository>().InsertAsync(new WeComMemberPresence(Guid.NewGuid(), null, AttendanceTestData.EmployeeAWeComId, PreviousSync));
            var employees = GetRequiredService<IEmployeeRepository>();
            var li = await employees.GetAsync(AttendanceTestData.EmployeeBId);
            li.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "u002");
            await employees.UpdateAsync(li);
        });

        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new("u001", "测试一"), new("u002", AttendanceTestData.EmployeeBName) });
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch> { Punch("u001", 0), Punch("u002", 0) });
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComDayRule>
            {
                new("u001", new DateTime(2026, 1, 13, 16, 0, 0, DateTimeKind.Utc), "白班", new[] { new WeComShiftSegment(9 * 3600, 18 * 3600) }),
                new("u002", new DateTime(2026, 1, 13, 16, 0, 0, DateTimeKind.Utc), "白班", new[] { new WeComShiftSegment(9 * 3600, 18 * 3600) })
            });
        NoApprovals();
        Gone(AttendanceTestData.EmployeeAWeComId);

        var result = await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null);

        var run = await WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetAsync(result.Id, includeDetails: true));
        var startedAt = run.StartedAtUtc;
        // 绑了账号的 zhangsan 不在通讯录也请求；窗口从水位往前 1 天到本次开始
        await _client.Received(1).GetPunchesAsync(Arg.Any<WeComConnection>(),
            Arg.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { "u001", "u002", AttendanceTestData.EmployeeAWeComId })), PreviousSync.AddDays(-1), startedAt, Arg.Any<CancellationToken>());
        // 日报按当地整天取，多查前一天判夜班归属：上海 01-12 零点到 01-16 零点
        await _client.Received(1).GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(),
            new DateTime(2026, 1, 11, 16, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 15, 16, 0, 0, DateTimeKind.Utc), Arg.Any<CancellationToken>());

        run.Source.ShouldBe(SyncSource.WeComAttendance);
        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        (run.Members, run.MembersMissing, run.PunchesCreated, run.PunchesStaged, run.RuleDays).ShouldBe((2, 1, 1, 1, 2));
        run.Items.Select(i => i.Type).ShouldBe(new[] { SyncRunItemType.MemberDeleted, SyncRunItemType.InferredLeaveChanged }, ignoreOrder: true);
        var deleted = run.Items.Single(i => i.Type == SyncRunItemType.MemberDeleted);
        deleted.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        deleted.WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        // 上次同步在上海 01-14 10:00，发现于 01-15 08:00：两天都可能不全
        deleted.Message.ShouldContain("2026-01-14、2026-01-15");

        var batch = (await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().GetListAsync())).ShouldHaveSingleItem();
        (batch.Kind, batch.Origin, batch.SyncRunId).ShouldBe((ImportKind.Punch, ImportBatchOrigin.Sync, (Guid?)run.Id));
        var punches = await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().GetListAsync());
        punches.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);

        var watermark = await GetRequiredService<ISettingProvider>().GetOrNullAsync(AttendanceSettings.WeComPunchSyncedUntilUtc);
        DateTime.Parse(watermark!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal).ShouldBe(startedAt);

        var presences = await WithUnitOfWorkAsync(() => GetRequiredService<IWeComMemberPresenceRepository>().GetAllAsync());
        presences.Select(p => (p.Account, p.MissingSinceUtc)).OrderBy(p => p.Account)
            .ShouldBe(new (string, DateTime?)[] { ("u001", null), ("u002", null), (AttendanceTestData.EmployeeAWeComId, startedAt) });
    }

    [Theory]
    // 通讯录为空
    [InlineData(0, true)]
    // 20 个在册账号一次不见 11 个：≥ 10 且过半
    [InlineData(9, true)]
    // 不见 10 个，恰好一半：照常记录
    [InlineData(10, false)]
    public async Task A_shrunken_member_list_leaves_presence_alone_and_the_sync_goes_on(int remaining, bool suspicious)
    {
        await ConfigureWeComAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, PreviousSync.ToString("O", CultureInfo.InvariantCulture));
        // zhangsan 绑定张三，排在最后，总在不见的那一批里
        var others = Enumerable.Range(1, 19).Select(i => $"u{i:000}").ToList();
        await WithUnitOfWorkAsync(() => GetRequiredService<IWeComMemberPresenceRepository>().InsertManyAsync(
            others.Append(AttendanceTestData.EmployeeAWeComId).Select(a => new WeComMemberPresence(Guid.NewGuid(), null, a, PreviousSync))));

        _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(others.Take(remaining).Select(a => new WeComMember(a, a)).ToList());
        _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        NoApprovals();
        Gone(AttendanceTestData.EmployeeAWeComId);

        var run = await RunRecordAsync((await _runner.RunAsync(SyncTrigger.Scheduled, null, null, null, null)).Id);

        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        await _client.Received().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        var presences = await WithUnitOfWorkAsync(() => GetRequiredService<IWeComMemberPresenceRepository>().GetAllAsync());
        if (suspicious)
        {
            var item = run.Items.ShouldHaveSingleItem();
            item.Type.ShouldBe(SyncRunItemType.MemberListSuspicious);
            item.Message.ShouldContain($"返回 {remaining} 人");
            run.MembersMissing.ShouldBe(0);
            presences.ShouldAllBe(p => p.MissingSinceUtc == null && p.LastSeenAtUtc == PreviousSync);
        }
        else
        {
            run.Items.Select(i => i.Type).ShouldBe(new[] { SyncRunItemType.MemberDeleted, SyncRunItemType.InferredLeaveChanged }, ignoreOrder: true);
            presences.Count(p => p.MissingSinceUtc != null).ShouldBe(10);
        }
    }

    [Fact]
    public async Task Sync_is_refused_while_another_one_holds_the_lock()
    {
        await ConfigureWeComAsync();
        await using (var held = await GetRequiredService<IAbpDistributedLock>().TryAcquireAsync(WeComAttendanceSyncRunner.LockName(null)))
        {
            held.ShouldNotBeNull();
            var error = await Should.ThrowAsync<BusinessException>(() => _runner.RunAsync(SyncTrigger.Manual, null, null, null, null));
            error.Code.ShouldBe(AttendanceErrorCodes.SyncAlreadyRunning);
        }
    }
}
