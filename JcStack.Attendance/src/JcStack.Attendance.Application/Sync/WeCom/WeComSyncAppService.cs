using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Settings;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.DistributedLocking;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Sync;

[Authorize(AttendancePermissions.Sync.Default)]
public class WeComSyncAppService : AttendanceAppService, IWeComSyncAppService
{
    private const string DateFormat = "yyyy-MM-dd";
    /// <summary>企微列单号接口一次最多查 31 天。</summary>
    private const int ControlLookbackDays = 31;
    /// <summary>每类最多抽几张单读控件（技术常量）：控件随审批模板走，几张就够，多了只是多耗接口次数。</summary>
    private const int ControlSampleSize = 5;
    private static readonly SyncRunStatus[] SucceededStatuses = [SyncRunStatus.Succeeded, SyncRunStatus.PartiallySucceeded];

    private readonly ISettingManager _settingManager;
    private readonly WeComConnectionReader _connections;
    private readonly IWeComClient _client;
    private readonly ISyncRunRepository _runs;
    private readonly IAbpDistributedLock _lock;

    public WeComSyncAppService(ISettingManager settingManager, WeComConnectionReader connections, IWeComClient client,
        ISyncRunRepository runs, IAbpDistributedLock distributedLock)
    {
        _settingManager = settingManager; _connections = connections; _client = client;
        _runs = runs; _lock = distributedLock;
    }

    [Authorize(AttendancePermissions.Sync.Configure)]
    public virtual async Task<WeComSyncSettingsDto> GetSettingsAsync()
        => new()
        {
            CorpId = await ReadAsync(AttendanceSettings.WeComCorpId),
            AppSecretConfigured = await ReadAsync(AttendanceSettings.WeComAppSecret) != null,
            SyncFrom = ParseDate(await ReadAsync(AttendanceSettings.WeComSyncFrom)),
            ApprovalFields = ToDto(ApprovalFieldMap.Parse(await ReadAsync(AttendanceSettings.WeComApprovalFields))),
            ApprovalMonthsAround = await _connections.ReadApprovalMonthsAroundAsync(),
            AutoSyncTimes = WeComAutoSyncSchedule.Parse(await ReadAsync(AttendanceSettings.WeComAutoSyncTimes)).Select(WeComAutoSyncSchedule.Text).ToList()
        };

    // 管理员可以逐项填写，所以保存不要求三项齐全；是否可用由连接读取器判定
    [Authorize(AttendancePermissions.Sync.Configure)]
    public virtual async Task UpdateSettingsAsync(UpdateWeComSyncSettingsInput input)
    {
        var approvalFields = input.ApprovalFields is { } fields
            ? ApprovalFieldMap.Normalize(fields.LeaveReason, fields.LeaveCategory, fields.OutingReason, fields.OutingLocation,
                fields.TripReason, fields.TripDestination, fields.MakeupReason)
            : null;
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.WeComCorpId, input.CorpId?.Trim() ?? "");
        if (!string.IsNullOrWhiteSpace(input.AppSecret))
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.WeComAppSecret, input.AppSecret.Trim());
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.WeComSyncFrom,
            input.SyncFrom?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? "");
        if (approvalFields != null)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.WeComApprovalFields, approvalFields.Serialize());
        if (input.ApprovalMonthsAround is { } months)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.WeComApprovalMonthsAround, months.ToString(CultureInfo.InvariantCulture));
        if (input.AutoSyncTimes is { } times)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.WeComAutoSyncTimes,
                WeComAutoSyncSchedule.Serialize(WeComAutoSyncSchedule.Parse(string.Join(",", times))));
    }

    [Authorize(AttendancePermissions.Sync.Configure)]
    public virtual async Task<WeComConnectionTestResultDto> TestConnectionAsync()
    {
        var connection = await _connections.ReadAsync() ?? throw new BusinessException(AttendanceErrorCodes.WeComNotConfigured);
        try
        {
            return new WeComConnectionTestResultDto { Success = true, MemberCount = await _client.ProbeAsync(connection) };
        }
        catch (BusinessException ex) when (ex.Code == AttendanceErrorCodes.WeComRequestFailed)
        {
            // 客户端只往 Detail 里放接口名、错误码和截断后的 errmsg，不带密钥与响应体
            var text = L[ex.Code].Value;
            foreach (var key in ex.Data.Keys) text = text.Replace("{" + key + "}", ex.Data[key]?.ToString());
            return new WeComConnectionTestResultDto { Success = false, Error = text };
        }
    }

    public virtual async Task<WeComSyncStatusDto> GetStatusAsync()
    {
        var lastSucceeded = await _runs.FindLatestAsync(SyncSource.WeComAttendance, SyncMode.Apply, SucceededStatuses);
        var configured = await _connections.ReadAsync() != null;
        return new WeComSyncStatusDto
        {
            Configured = configured,
            LastSucceededAtUtc = lastSucceeded?.FinishedAtUtc,
            SyncedUntilUtc = ParseWatermark(await ReadAsync(AttendanceSettings.WeComPunchSyncedUntilUtc)),
            Running = await IsRunningAsync()
        };
    }

    [Authorize(AttendancePermissions.Sync.Configure)]
    public virtual async Task<WeComApprovalControlsDto> GetApprovalControlsAsync()
    {
        var connection = await _connections.ReadAsync() ?? throw new BusinessException(AttendanceErrorCodes.WeComNotConfigured);
        var toUtc = Clock.Now;
        var fromUtc = toUtc.AddDays(-ControlLookbackDays);
        return new WeComApprovalControlsDto
        {
            Leave = await ControlGroupAsync(connection, 1, fromUtc, toUtc),
            Makeup = await ControlGroupAsync(connection, 2, fromUtc, toUtc),
            Trip = await ControlGroupAsync(connection, 3, fromUtc, toUtc),
            Outing = await ControlGroupAsync(connection, 4, fromUtc, toUtc)
        };
    }

    /// <summary>单号以提交日期开头，按字符串倒序取前几张即最新的几张；查不到的单跳过。</summary>
    private async Task<WeComApprovalControlGroupDto> ControlGroupAsync(WeComConnection connection, int recordType, DateTime fromUtc, DateTime toUtc)
    {
        var numbers = await _client.ListApprovalNumbersAsync(connection, fromUtc, toUtc, recordType, null);
        if (numbers.Count == 0) return new WeComApprovalControlGroupDto { NoRecentApprovals = true };

        var approvals = new List<WeComApproval>();
        foreach (var spNo in numbers.Distinct(StringComparer.Ordinal).OrderByDescending(n => n, StringComparer.Ordinal).Take(ControlSampleSize))
        {
            var lookup = await _client.GetApprovalAsync(connection, spNo);
            if (lookup.ErrCode == 0 && lookup.Approval is { } approval) approvals.Add(approval);
        }
        return new WeComApprovalControlGroupDto
        {
            Controls = ApprovalControlCatalog.Merge(approvals)
                .Select(c => new WeComApprovalControlDto { Id = c.Id, Title = c.Title, Type = c.Type, Count = c.Count })
                .ToList()
        };
    }

    private static WeComApprovalFieldsDto ToDto(ApprovalFieldMap map) => new()
    {
        LeaveReason = map.LeaveReason.ToList(), LeaveCategory = map.LeaveCategory.ToList(),
        OutingReason = map.OutingReason.ToList(), OutingLocation = map.OutingLocation.ToList(),
        TripReason = map.TripReason.ToList(), TripDestination = map.TripDestination.ToList(),
        MakeupReason = map.MakeupReason.ToList()
    };

    private async Task<bool> IsRunningAsync()
    {
        await using var handle = await _lock.TryAcquireAsync(WeComAttendanceSyncRunner.LockName(CurrentTenant.Id), TimeSpan.Zero);
        return handle == null;
    }

    private async Task<string?> ReadAsync(string name)
        => await SettingProvider.GetOrNullAsync(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static DateOnly? ParseDate(string? stored)
        => DateOnly.TryParseExact(stored, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static DateTime? ParseWatermark(string? stored)
        => DateTime.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc) ? utc : null;
}
