using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Settings;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DistributedLocking;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComSyncAppServiceTests : AttendanceEntityFrameworkCoreTestBase
{
    private const string Secret = "wx-s3cr3t";

    private readonly IWeComSyncAppService _service;

    public WeComSyncAppServiceTests()
    {
        _service = GetRequiredService<IWeComSyncAppService>();
    }

    private static UpdateWeComSyncSettingsInput Input(string? secret = Secret, DateOnly? syncFrom = null) => new()
    {
        CorpId = " wx-corp ", AppSecret = secret, SyncFrom = syncFrom ?? new DateOnly(2026, 1, 1)
    };

    private Task<string?> SettingAsync(string name) => GetRequiredService<ISettingProvider>().GetOrNullAsync(name);

    [Fact]
    public async Task Settings_never_return_secret_and_a_blank_secret_keeps_the_saved_one()
    {
        await _service.UpdateSettingsAsync(Input());
        await _service.UpdateSettingsAsync(Input(secret: "  "));

        var dto = await _service.GetSettingsAsync();

        dto.CorpId.ShouldBe("wx-corp");
        dto.AppSecretConfigured.ShouldBeTrue();
        dto.SyncFrom.ShouldBe(new DateOnly(2026, 1, 1));
        JsonSerializer.Serialize(dto).ShouldNotContain(Secret);
        (await SettingAsync(AttendanceSettings.WeComAppSecret)).ShouldBe(Secret);
        (await SettingAsync(AttendanceSettings.WeComSyncFrom)).ShouldBe("2026-01-01");
    }

    [Fact]
    public async Task Approval_fields_are_saved_normalized_and_a_request_without_them_keeps_the_saved_map()
    {
        var input = Input();
        input.ApprovalFields = new WeComApprovalFieldsDto { LeaveReason = [" item-1 ", "item-1", ""], OutingLocation = ["Text-2"] };
        await _service.UpdateSettingsAsync(input);
        await _service.UpdateSettingsAsync(Input());

        var fields = (await _service.GetSettingsAsync()).ApprovalFields;
        fields.LeaveReason.ShouldBe(["item-1"]);
        fields.OutingLocation.ShouldBe(["Text-2"]);
        fields.MakeupReason.ShouldBeEmpty();
    }

    [Fact]
    public async Task Approval_months_are_saved_and_a_request_without_them_keeps_the_saved_value()
    {
        var input = Input();
        input.ApprovalMonthsAround = 0;
        await _service.UpdateSettingsAsync(input);
        await _service.UpdateSettingsAsync(Input());

        (await _service.GetSettingsAsync()).ApprovalMonthsAround.ShouldBe(0);
    }

    [Fact]
    public async Task Approval_controls_merge_the_latest_approvals_of_each_kind()
    {
        var client = GetRequiredService<IWeComClient>();
        (await Should.ThrowAsync<BusinessException>(() => _service.GetApprovalControlsAsync())).Code.ShouldBe(AttendanceErrorCodes.WeComNotConfigured);
        await _service.UpdateSettingsAsync(Input());
        client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(3) == 1 ? new List<string> { "202601050001", "202601120002", "202601130003" } : new List<string>());
        static WeComApproval Leave(string spNo, params WeComApprovalControl[] controls)
            => new(spNo, 2, "u001", new DateTime(2026, 1, 12, 1, 0, 0, DateTimeKind.Utc), null, null, null, null, new WeComApprovalExtras(controls, [], [], []));
        client.GetApprovalAsync(Arg.Any<WeComConnection>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => call.ArgAt<string>(1) switch
        {
            "202601130003" => new WeComApprovalLookup(null, 301025, "no data"),
            "202601120002" => new WeComApprovalLookup(Leave("202601120002", new WeComApprovalControl("item-1", "Textarea", "请假事由", "家中有事"), new WeComApprovalControl("Selector-2", "Selector", "类别", "事务")), 0, null),
            _ => new WeComApprovalLookup(Leave("202601050001", new WeComApprovalControl("item-1", "Text", "事由", "看病")), 0, null)
        });

        var controls = await _service.GetApprovalControlsAsync();

        controls.Leave.NoRecentApprovals.ShouldBeFalse();
        controls.Leave.Controls.Select(c => (c.Id, c.Title, c.Type, c.Count))
            .ShouldBe(new (string, string?, string, int)[] { ("item-1", "请假事由", "Textarea", 2), ("Selector-2", "类别", "Selector", 1) });
        controls.Outing.NoRecentApprovals.ShouldBeTrue();
        controls.Outing.Controls.ShouldBeEmpty();
        controls.Makeup.NoRecentApprovals.ShouldBeTrue();
        controls.Trip.NoRecentApprovals.ShouldBeTrue();
    }

    [Fact]
    public async Task Settings_can_be_saved_step_by_step_and_stay_unusable_until_complete()
    {
        await _service.UpdateSettingsAsync(new UpdateWeComSyncSettingsInput { CorpId = "wx-corp" });

        var status = await _service.GetStatusAsync();
        status.Configured.ShouldBeFalse();
        (await _service.GetSettingsAsync()).AppSecretConfigured.ShouldBeFalse();

        await _service.UpdateSettingsAsync(Input());
        (await _service.GetStatusAsync()).Configured.ShouldBeTrue();
    }

    [Fact]
    public async Task Status_reports_the_watermark_the_last_success_and_whether_a_sync_is_running()
    {
        await _service.UpdateSettingsAsync(Input());
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComPunchSyncedUntilUtc, "2026-01-14T02:00:00.0000000Z");
        var finished = new DateTime(2026, 1, 14, 3, 0, 0, DateTimeKind.Utc);
        await WithUnitOfWorkAsync(async () =>
        {
            var run = new SyncRun(Guid.NewGuid(), null, SyncSource.WeComAttendance, SyncTrigger.Scheduled, SyncMode.Apply, null, finished.AddMinutes(-5));
            run.Complete(finished, new SyncRunCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
            var failed = new SyncRun(Guid.NewGuid(), null, SyncSource.WeComAttendance, SyncTrigger.Scheduled, SyncMode.Apply, null, finished.AddDays(1));
            failed.Fail(finished.AddDays(1), "x");
            var repository = GetRequiredService<ISyncRunRepository>();
            await repository.InsertAsync(run);
            await repository.InsertAsync(failed);
        });

        var status = await _service.GetStatusAsync();

        status.LastSucceededAtUtc.ShouldBe(finished);
        status.SyncedUntilUtc.ShouldBe(new DateTime(2026, 1, 14, 2, 0, 0, DateTimeKind.Utc));
        status.Running.ShouldBeFalse();

        await using var held = await GetRequiredService<IAbpDistributedLock>().TryAcquireAsync(WeComAttendanceSyncRunner.LockName(null));
        held.ShouldNotBeNull();
        (await _service.GetStatusAsync()).Running.ShouldBeTrue();
    }

    [Fact]
    public async Task Test_connection_reports_the_member_count_or_a_secret_free_error()
    {
        var client = GetRequiredService<IWeComClient>();
        (await Should.ThrowAsync<BusinessException>(() => _service.TestConnectionAsync())).Code.ShouldBe(AttendanceErrorCodes.WeComNotConfigured);
        await _service.UpdateSettingsAsync(Input());
        client.ProbeAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>()).Returns(88);

        var ok = await _service.TestConnectionAsync();
        ok.Success.ShouldBeTrue();
        ok.MemberCount.ShouldBe(88);

        client.ProbeAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new BusinessException(AttendanceErrorCodes.WeComRequestFailed).WithData("Detail", "gettoken: 40013 invalid corpid"));
        var failed = await _service.TestConnectionAsync();
        failed.Success.ShouldBeFalse();
        failed.Error!.ShouldContain("gettoken: 40013");
        failed.Error!.ShouldNotContain(Secret);
    }

}
