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

public class WeComEmployeeSync_Tests : AttendanceEntityFrameworkCoreTestBase
{
    // 测试时钟停在 2026-01-15 00:00Z（上海 08:00）；周期取已过去的周一到周五
    private static readonly DateOnly From = Jan(5), To = Jan(9);
    private static readonly DateTime FromUtc = new(2026, 1, 4, 16, 0, 0, DateTimeKind.Utc);
    /// <summary>周五夜班的窗口结束：周六上海 09:00，晚于周期结束日的当地次日零点。</summary>
    private static readonly DateTime PunchToUtc = new(2026, 1, 10, 1, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime PreviousSync = new(2026, 1, 14, 2, 0, 0, DateTimeKind.Utc);
    private const string AccountA = AttendanceTestData.EmployeeAWeComId;

    private readonly WeComAttendanceSyncRunner _runner;
    private readonly IWeComClient _client;

    public WeComEmployeeSync_Tests()
    {
        _runner = GetRequiredService<WeComAttendanceSyncRunner>();
        _client = GetRequiredService<IWeComClient>();
    }

    private static DateOnly Jan(int day) => new(2026, 1, day);
    private static DateTime At(int day, int hour) => new(2026, 1, day, hour, 0, 0, DateTimeKind.Utc);

    private async Task ConfigureAsync()
    {
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComCorpId, "corp");
        await settings.SetGlobalAsync(AttendanceSettings.WeComAppSecret, "secret");
        await settings.SetGlobalAsync(AttendanceSettings.WeComSyncFrom, "2026-01-01");
        Members(AccountA, "u001");
        Punches();
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<string>());
    }

    private void Members(params string[] accounts)
        => _client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(accounts.Select(a => new WeComMember(a, a)).ToList());

    private void Punches(params WeComPunch[] punches)
        => _client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(punches.ToList());

    private static WeComPunch PunchOf(string account, DateTime atUtc) => new(account, 1, "白班", "上班打卡", "", atUtc, atUtc);

    /// <summary>周一到周五 08:00–17:30 的固定班，给这些员工排上。</summary>
    private Task AssignShiftAsync(params Guid[] employeeIds) => WithUnitOfWorkAsync(async () =>
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "S1", "S", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G1", "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        await GetRequiredService<IShiftRepository>().InsertAsync(shift);
        await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group);
        foreach (var id in employeeIds)
            await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, id, group.Id, Jan(1), null, AssignmentSource.Manual, null));
    });

    private async Task<SyncRun> SyncAsync(DateOnly? from = null, DateOnly? to = null, DateTime? punchToUtc = null)
    {
        var run = await _runner.RunForEmployeeAsync(AttendanceTestData.EmployeeAId, from ?? From, to ?? To, punchToUtc ?? PunchToUtc, null);
        return await RunRecordAsync(run.Id);
    }

    private Task<SyncRun> RunRecordAsync(Guid id) => WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetAsync(id, includeDetails: true));
    private Task<List<ImportBatch>> BatchesAsync() => WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().GetListAsync());
    private Task<List<RecalculationRun>> RecalculationsAsync() => WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetListAsync());
    private Task<List<AttendanceDay>> DaysAsync(Guid employeeId, DateOnly? from = null, DateOnly? to = null)
        => WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().GetListAsync(employeeId, from ?? From, to ?? To));
    private Task<List<PunchRecord>> PunchRecordsAsync(Guid employeeId)
        => WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().GetListAsync(employeeId, At(1, 0), At(31, 0)));

    /// <summary>按人同步只查得到本人的日报：别人那天的观测才说明日报已生成，本人的旧观测不算。</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Missing_day_is_judged_by_stored_reports_of_other_employees(bool observedByOther, int kept)
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);
        Punches(PunchOf(AccountA, At(7, 0)));
        await SyncAsync();
        (await PunchRecordsAsync(AttendanceTestData.EmployeeAId)).Count.ShouldBe(1);
        var observedId = observedByOther ? AttendanceTestData.EmployeeBId : AttendanceTestData.EmployeeAId;
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRuleObservationRepository>().InsertAsync(
            new EmployeeRuleObservation(Guid.NewGuid(), null, Guid.NewGuid(), observedId, Jan(7), "白班", 7)));
        var missing = new DateTime(2026, 1, 6, 16, 0, 0, DateTimeKind.Utc);
        _client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<WeComDayRule>)WeComDayRuleStubs.EveryDay(call).Where(r => r.DateUtc != missing).ToList());

        await SyncAsync();

        (await PunchRecordsAsync(AttendanceTestData.EmployeeAId)).Count.ShouldBe(kept);
        (await WithUnitOfWorkAsync(() => GetRequiredService<IWeComUnwrittenPunchRepository>().GetListAsync())).Count.ShouldBe(1 - kept);
    }

    [Fact]
    public async Task OnlyThatEmployee()
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId);
        var watermark = PreviousSync.ToString("O", CultureInfo.InvariantCulture);
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, watermark);
        await settings.SetGlobalAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc, watermark);
        var punchB = new PunchRecord(Guid.NewGuid(), null, AttendanceTestData.EmployeeBId, At(5, 0), PunchSource.WeCom, PunchKind.Normal, "b|2026-01-05 08:00", null, null);
        await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().InsertAsync(punchB));
        var runB = await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(From, To, new[] { AttendanceTestData.EmployeeBId }));
        var daysBefore = await DaysAsync(AttendanceTestData.EmployeeBId);
        daysBefore.Count.ShouldBe(5);
        Punches(PunchOf(AccountA, At(5, 0)));

        var run = await SyncAsync();

        run.PunchesCreated.ShouldBe(1);
        (await PunchRecordsAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem();
        var daysAfter = await DaysAsync(AttendanceTestData.EmployeeBId);
        daysAfter.Select(d => (d.Date, d.RecalculationRunId, d.CalculatedAtUtc)).ShouldBe(daysBefore.Select(d => (d.Date, (Guid?)runB.Id, d.CalculatedAtUtc)));
        (await PunchRecordsAsync(AttendanceTestData.EmployeeBId)).ShouldHaveSingleItem().Id.ShouldBe(punchB.Id);
        (await DaysAsync(AttendanceTestData.EmployeeAId)).Count.ShouldBe(5);

        await _client.Received().GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { AccountA })), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        await _client.DidNotReceive().GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Is<IReadOnlyList<string>>(a => !a.SequenceEqual(new[] { AccountA })), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        await _client.DidNotReceive().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Is<string?>(c => c != AccountA), Arg.Any<CancellationToken>());
        (await WithUnitOfWorkAsync(() => GetRequiredService<IWeComMemberPresenceRepository>().GetAllAsync())).ShouldBeEmpty();
        var provider = GetRequiredService<ISettingProvider>();
        (await provider.GetOrNullAsync(AttendanceSettings.WeComPunchSyncedUntilUtc)).ShouldBe(watermark);
        (await provider.GetOrNullAsync(AttendanceSettings.WeComApprovalSyncedUntilUtc)).ShouldBe(watermark);
    }

    [Fact]
    public async Task Account_the_api_does_not_know_fails_the_sync_and_never_marks_leave()
    {
        await ConfigureAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(LocalizationSettingNames.DefaultLanguage, "zh-Hans");
        _client.FindGoneAccountsAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<string> { AccountA });

        var ex = await Should.ThrowAsync<BusinessException>(() => _runner.RunForEmployeeAsync(AttendanceTestData.EmployeeAId, From, To, PunchToUtc, null));

        ex.Code.ShouldBe(AttendanceErrorCodes.WeComAccountNotInDirectory);
        var run = (await WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetListAsync())).ShouldHaveSingleItem();
        run.Status.ShouldBe(SyncRunStatus.Failed);
        run.FinishedAtUtc.ShouldNotBeNull();
        run.FailureReason.ShouldNotBeNull().ShouldContain("账号");
        (await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().GetAsync(AttendanceTestData.EmployeeAId))).Status.ShouldBe(EmployeeStatus.Active);
        (await BatchesAsync()).ShouldBeEmpty();
        (await RecalculationsAsync()).ShouldBeEmpty();
        await _client.DidNotReceive().GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoNewData_StillRecalculatesAndAdvancesEnd()
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);

        var run = await SyncAsync();

        run.Status.ShouldBe(SyncRunStatus.Succeeded);
        var batch = (await BatchesAsync()).ShouldHaveSingleItem();
        (batch.Kind, batch.Origin, batch.SyncRunId, batch.EmployeeId).ShouldBe((ImportKind.Punch, ImportBatchOrigin.Sync, (Guid?)run.Id, (Guid?)AttendanceTestData.EmployeeAId));
        (batch.DataFrom, batch.DataTo).ShouldBe(((DateOnly?)From, (DateOnly?)To));
        var recalculation = (await RecalculationsAsync()).ShouldHaveSingleItem();
        recalculation.FromEmployeeSync.ShouldBeTrue();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((From, To));
        recalculation.EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
        // 数据终点前进后，一张卡都没有的日子算出旷工，而不是一直未核算
        var days = await DaysAsync(AttendanceTestData.EmployeeAId);
        days.Count.ShouldBe(5);
        days.ShouldAllBe(d => d.Figures.AbsentMinutes > 0);
    }

    [Fact]
    public async Task PunchWindow_UsesPunchToUtc()
    {
        await ConfigureAsync();
        var overnight = At(9, 22);
        Punches(PunchOf(AccountA, overnight));

        await SyncAsync();

        await _client.Received(1).GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), FromUtc, PunchToUtc, Arg.Any<CancellationToken>());
        (await PunchRecordsAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem().PunchTimeUtc.ShouldBe(overnight);
        (await BatchesAsync()).ShouldHaveSingleItem().DataTo.ShouldBe(To);
        // 日报仍只到周期结束日：次日的规则不归这个周期
        await _client.Received(1).GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), FromUtc.AddDays(-1), new DateTime(2026, 1, 9, 16, 0, 0, DateTimeKind.Utc), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Approvals_OutsidePeriod_Dropped()
    {
        await ConfigureAsync();
        var bySpNo = new Dictionary<string, WeComApproval>
        {
            ["BEFORE"] = Leave("BEFORE", At(2, 2), At(2, 4)),
            ["CROSS"] = Leave("CROSS", At(8, 2), At(12, 4)),
            ["AFTER"] = Leave("AFTER", At(12, 2), At(12, 4))
        };
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(3) == 1 ? bySpNo.Keys.ToList() : new List<string>());
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new WeComApprovalLookup(bySpNo[call.ArgAt<string>(1)], 0, null));

        var run = await SyncAsync();

        run.ApprovalsCreated.ShouldBe(1);
        (await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync())).ShouldHaveSingleItem().ExternalRecordId.ShouldBe("CROSS");
        var batch = (await BatchesAsync()).Single(b => b.Kind == ImportKind.Leave);
        batch.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        (batch.DataFrom, batch.DataTo).ShouldBe(((DateOnly?)From, (DateOnly?)To));
        // 列表按提交时间，从周期起点往前 31 天查到现在：月底提交下月初才休、事后补交的单都不漏
        await _client.Received().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), FromUtc.AddDays(-31), Arg.Any<DateTime>(), 1, AccountA, Arg.Any<CancellationToken>());
        await _client.Received().ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Is<DateTime>(t => t >= At(15, 0)), 1, AccountA, Arg.Any<CancellationToken>());
    }

    private void Approvals(params WeComApproval[] approvals)
    {
        var bySpNo = approvals.ToDictionary(a => a.SpNo);
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(3) == 1 ? bySpNo.Keys.ToList() : new List<string>());
        _client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new WeComApprovalLookup(bySpNo[call.ArgAt<string>(1)], 0, null));
    }

    [Fact]
    public async Task Approval_BelongingToAnotherApplicant_NotWritten()
    {
        await ConfigureAsync();
        Approvals(Leave("OTHER", At(7, 2), At(7, 4)) with { ApplicantUserId = "u001" }, Leave("MINE", At(8, 2), At(8, 4)));

        var run = await SyncAsync();

        run.ApprovalsCreated.ShouldBe(1);
        (await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync())).ShouldHaveSingleItem().ExternalRecordId.ShouldBe("MINE");
    }

    [Fact]
    public async Task Approval_CrossingThePeriod_ExtendsTheEmployeeRecalculation()
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);
        Approvals(Leave("CROSS", At(8, 2), At(12, 4)));

        await SyncAsync();

        var recalculation = (await RecalculationsAsync()).ShouldHaveSingleItem();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((From, Jan(12)));
        recalculation.EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
    }

    [Fact]
    public async Task UnchangedApproval_DoesNotExtendTheRecalculation()
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);
        Approvals(Leave("CROSS", At(8, 2), At(12, 4)));
        await SyncAsync();

        await SyncAsync();

        var recalculations = (await RecalculationsAsync()).OrderBy(r => r.CreationTime).ToList();
        recalculations.Count.ShouldBe(2);
        (recalculations[1].DateFrom, recalculations[1].DateTo).ShouldBe((From, To));
    }

    private static WeComApproval Leave(string spNo, DateTime beginUtc, DateTime endUtc)
        => new(spNo, 2, AccountA, At(1, 1), At(1, 2), new WeComVacation("事假", new WeComDateRange("hour", beginUtc, endUtc, (long)(endUtc - beginUtc).TotalSeconds)), null, null);

    [Fact]
    public async Task PeriodStartsToday_UnfinishedDayNotAbsent()
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);
        var today = Jan(15);

        await SyncAsync(today, today, At(15, 12));

        // 数据终点已到今天，挡住当天的只有「窗口未结束」：作业跑到了这一天并跳过
        (await BatchesAsync()).ShouldHaveSingleItem().DataTo.ShouldBe(today);
        var recalculation = (await RecalculationsAsync()).ShouldHaveSingleItem();
        recalculation.Status.ShouldBe(RecalculationRunStatus.Completed);
        (recalculation.Succeeded, recalculation.Skipped).ShouldBe((0, 1));
        (await DaysAsync(AttendanceTestData.EmployeeAId, today, today)).ShouldBeEmpty();
    }

    [Fact]
    public async Task RecalculationBusy_ReportedNotFailed()
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);
        var busy = new RecalculationRun(Guid.NewGuid(), null, From, To, new[] { AttendanceTestData.EmployeeBId }, 5);
        await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().InsertAsync(busy));
        Punches(PunchOf(AccountA, At(5, 0)));

        var run = await SyncAsync();

        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        run.Items.ShouldHaveSingleItem().Type.ShouldBe(SyncRunItemType.RecalculationSkipped);
        run.PunchesCreated.ShouldBe(1);
        (await PunchRecordsAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem();
        (await BatchesAsync()).ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        (await RecalculationsAsync()).ShouldHaveSingleItem().Id.ShouldBe(busy.Id);
        (await DaysAsync(AttendanceTestData.EmployeeAId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ClientFailsMidway_RunFailed_RetryIdempotent()
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);
        Punches(PunchOf(AccountA, At(5, 0)));
        var failing = true;
        _client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => failing
                ? throw new BusinessException(AttendanceErrorCodes.WeComRequestFailed).WithData("Detail", "oa/getapprovalinfo 45009 rate limit")
                : new List<string>());

        var ex = await Should.ThrowAsync<BusinessException>(() => _runner.RunForEmployeeAsync(AttendanceTestData.EmployeeAId, From, To, PunchToUtc, null));

        ex.Code.ShouldBe(AttendanceErrorCodes.WeComRequestFailed);
        var failed = (await WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetListAsync())).ShouldHaveSingleItem();
        failed.Status.ShouldBe(SyncRunStatus.Failed);
        failed.FailureReason.ShouldNotBeNull().ShouldContain("45009");
        (await PunchRecordsAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem();
        (await RecalculationsAsync()).ShouldBeEmpty();

        failing = false;
        var retried = await SyncAsync();

        retried.Status.ShouldBe(SyncRunStatus.Succeeded);
        retried.PunchesCreated.ShouldBe(0);
        (await PunchRecordsAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem();
        (await RecalculationsAsync()).ShouldHaveSingleItem();
    }

    [Theory]
    // 周期前两天已封账：只算没封账的日子
    [InlineData(6, 7)]
    // 整段都封账：不发起，也不报错
    [InlineData(9, null)]
    public async Task Closed_days_are_left_out_of_the_recalculation(int closedThrough, int? expectedFrom)
    {
        await ConfigureAsync();
        await AssignShiftAsync(AttendanceTestData.EmployeeAId);
        await WithUnitOfWorkAsync(async () =>
        {
            var period = new AttendancePeriod(Guid.NewGuid(), null, "closed", From, Jan(closedThrough));
            period.Close(null, At(10, 0), 480);
            await GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period);
        });

        var run = await SyncAsync();

        run.Status.ShouldBe(SyncRunStatus.Succeeded);
        run.Items.ShouldBeEmpty();
        var recalculations = await RecalculationsAsync();
        if (expectedFrom is { } start)
        {
            var recalculation = recalculations.ShouldHaveSingleItem();
            (recalculation.DateFrom, recalculation.DateTo).ShouldBe((Jan(start), To));
        }
        else
        {
            recalculations.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Refused_while_another_sync_holds_the_lock()
    {
        await ConfigureAsync();

        await using (await GetRequiredService<IAbpDistributedLock>().TryAcquireAsync(WeComAttendanceSyncRunner.LockName(null)))
        {
            var ex = await Should.ThrowAsync<BusinessException>(() => _runner.RunForEmployeeAsync(AttendanceTestData.EmployeeAId, From, To, PunchToUtc, null));
            ex.Code.ShouldBe(AttendanceErrorCodes.SyncAlreadyRunning);
        }

        (await WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetListAsync())).ShouldBeEmpty();
    }
}
