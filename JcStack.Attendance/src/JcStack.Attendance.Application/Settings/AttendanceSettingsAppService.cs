using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Settlement;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settings;

[Authorize(AttendancePermissions.Settings.Default)]
public class AttendanceSettingsAppService : AttendanceAppService, IAttendanceSettingsAppService
{
    private readonly ISettingManager _settingManager;

    public AttendanceSettingsAppService(ISettingManager settingManager) => _settingManager = settingManager;

    public virtual async Task<AttendanceSettingsDto> GetAsync()
    {
        var defaultAttendanceGroupId = await SettingProvider.GetOrNullAsync(AttendanceSettings.DefaultAttendanceGroupId);
        var makeupAcceptanceDays = await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcMakeupAcceptanceDays);
        var requestAcceptanceDays = await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcRequestAcceptanceDays);
        var penaltyThreshold = await SettingProvider.GetOrNullAsync(AttendanceSettings.HrReportLateEarlyPenaltyThresholdMinutes);
        var penaltyDays = await SettingProvider.GetOrNullAsync(AttendanceSettings.HrReportLateEarlyPenaltyDays);
        var penaltySecondThreshold = await SettingProvider.GetOrNullAsync(AttendanceSettings.HrReportLateEarlyPenaltySecondThresholdMinutes);
        var penaltySecondDays = await SettingProvider.GetOrNullAsync(AttendanceSettings.HrReportLateEarlyPenaltySecondDays);
        var rosterRoot = await SettingProvider.GetOrNullAsync(AttendanceSettings.ImportHrRosterRootDepartment);
        var absenceHintDays = await SettingProvider.GetOrNullAsync(AttendanceSettings.HintConsecutiveAbsenceDays);
        return new AttendanceSettingsDto
        {
            DefaultAttendanceGroupId = string.IsNullOrEmpty(defaultAttendanceGroupId) ? null : Guid.Parse(defaultAttendanceGroupId),
            ScheduleHorizonMonths = await SettingProvider.GetAsync<int>(AttendanceSettings.ScheduleHorizonMonths),
            ScheduleHorizonAutoRoll = await SettingProvider.GetAsync<bool>(AttendanceSettings.ScheduleHorizonAutoRoll),
            PeriodStartDay = await SettingProvider.GetAsync<int>(AttendanceSettings.PeriodStartDay),
            StandardWorkdayMinutes = await SettingProvider.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes),
            ScheduleWindowToleranceHours = await SettingProvider.GetAsync<int>(AttendanceSettings.ScheduleWindowToleranceHours),
            HalfDaySplitTime = TimeSpan.Parse(await GetRequiredAsync(AttendanceSettings.CalcHalfDaySplitTime)),
            MakeupAcceptanceDays = string.IsNullOrEmpty(makeupAcceptanceDays) ? null : int.Parse(makeupAcceptanceDays),
            RequestAcceptanceDays = string.IsNullOrEmpty(requestAcceptanceDays) ? null : int.Parse(requestAcceptanceDays),
            HrReportLateEarlyPenaltyThresholdMinutes = string.IsNullOrEmpty(penaltyThreshold) ? null : int.Parse(penaltyThreshold, CultureInfo.InvariantCulture),
            HrReportLateEarlyPenaltyDays = string.IsNullOrEmpty(penaltyDays) ? null : decimal.Parse(penaltyDays, CultureInfo.InvariantCulture),
            HrReportLateEarlyPenaltySecondThresholdMinutes = string.IsNullOrEmpty(penaltySecondThreshold) ? null : int.Parse(penaltySecondThreshold, CultureInfo.InvariantCulture),
            HrReportLateEarlyPenaltySecondDays = string.IsNullOrEmpty(penaltySecondDays) ? null : decimal.Parse(penaltySecondDays, CultureInfo.InvariantCulture),
            HrReportMakeupCountIncludesMissingCards = await SettingProvider.GetAsync<bool>(AttendanceSettings.HrReportMakeupCountIncludesMissingCards),
            HrReportFullAttendanceByWeekdayQuota = await SettingProvider.GetAsync<bool>(AttendanceSettings.HrReportFullAttendanceByWeekdayQuota),
            HrRosterRootDepartment = string.IsNullOrWhiteSpace(rosterRoot) ? null : rosterRoot,
            ExemptHireDate = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcExemptHireDate),
            ExemptLeaveDate = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcExemptLeaveDate),
            HolidaysAutoFill = await SettingProvider.GetAsync<bool>(AttendanceSettings.HolidaysAutoFill),
            ConsecutiveAbsenceHintDays = string.IsNullOrEmpty(absenceHintDays) ? null : int.Parse(absenceHintDays, CultureInfo.InvariantCulture),
            PublicHolidayCountsAsAttendance = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcPublicHolidayCountsAsAttendance),
            HalfDayByWorkMinutes = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcHalfDayByWorkMinutes),
            MultiSegmentWorkByOuterPunches = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcMultiSegmentWorkByOuterPunches),
            SegmentWorkByOnePunch = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcSegmentWorkByOnePunch),
            DeductRaisedLeaveFromWork = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcDeductRaisedLeaveFromWork),
            ScheduledDaysCoverWholePeriod = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcScheduledDaysCoverWholePeriod),
            ScheduledDaysFollowGroupPattern = await SettingProvider.GetAsync<bool>(AttendanceSettings.CalcScheduledDaysFollowGroupPattern),
            LeaveTypesCountedAsAttendance = AttendanceCreditRule.ParseLeaveTypes(await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendance)).OrderBy(t => t).ToList(),
            LeaveTypesCountedAsAttendanceGeneralHourly = AttendanceCreditRule.ParseLeaveTypes(await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourly)).OrderBy(t => t).ToList(),
            LeaveTypesCountedAsAttendanceGeneralHourlyWeekday = AttendanceCreditRule.ParseLeaveTypes(await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourlyWeekday)).OrderBy(t => t).ToList(),
            LeaveTypesCountedAsAttendanceHourly = AttendanceCreditRule.ParseLeaveTypes(await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceHourly)).OrderBy(t => t).ToList(),
            LeaveTypesCountedAsAttendancePiece = AttendanceCreditRule.ParseLeaveTypes(await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendancePiece)).OrderBy(t => t).ToList(),
            SaturdayOvertimePayTypes = Settlement.SaturdayOvertimePayTypes.Parse(await SettingProvider.GetOrNullAsync(AttendanceSettings.CalcSaturdayOvertimePayTypes)).OrderBy(t => t).ToList()
        };
    }

    // 口径只有 SettingDefinition 一个来源，这里不回落；取不到就是宿主没注册设置定义
    private async Task<string> GetRequiredAsync(string name)
        => await SettingProvider.GetOrNullAsync(name) ?? throw new AbpException($"Setting '{name}' is not defined.");

    [Authorize(AttendancePermissions.Settings.Update)]
    public virtual async Task UpdateAsync(AttendanceSettingsDto input)
    {
        CheckLateEarlyPenaltyLadder(input);
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.DefaultAttendanceGroupId, input.DefaultAttendanceGroupId?.ToString() ?? "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.ScheduleHorizonMonths, input.ScheduleHorizonMonths.ToString());
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.ScheduleHorizonAutoRoll, input.ScheduleHorizonAutoRoll.ToString().ToLowerInvariant());
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.PeriodStartDay, input.PeriodStartDay.ToString());
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.StandardWorkdayMinutes, input.StandardWorkdayMinutes.ToString());
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.ScheduleWindowToleranceHours, input.ScheduleWindowToleranceHours.ToString());
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcHalfDaySplitTime, input.HalfDaySplitTime.ToString());
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcMakeupAcceptanceDays, input.MakeupAcceptanceDays?.ToString() ?? "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcRequestAcceptanceDays, input.RequestAcceptanceDays?.ToString() ?? "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HrReportLateEarlyPenaltyThresholdMinutes, input.HrReportLateEarlyPenaltyThresholdMinutes?.ToString(CultureInfo.InvariantCulture) ?? "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HrReportLateEarlyPenaltyDays, input.HrReportLateEarlyPenaltyDays?.ToString(CultureInfo.InvariantCulture) ?? "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HrReportLateEarlyPenaltySecondThresholdMinutes, input.HrReportLateEarlyPenaltySecondThresholdMinutes?.ToString(CultureInfo.InvariantCulture) ?? "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HrReportLateEarlyPenaltySecondDays, input.HrReportLateEarlyPenaltySecondDays?.ToString(CultureInfo.InvariantCulture) ?? "");
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HintConsecutiveAbsenceDays, input.ConsecutiveAbsenceHintDays?.ToString(CultureInfo.InvariantCulture) ?? "");
        if (input.HrReportMakeupCountIncludesMissingCards is { } makeupIncludesMissing)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HrReportMakeupCountIncludesMissingCards, makeupIncludesMissing.ToString().ToLowerInvariant());
        if (input.HrReportFullAttendanceByWeekdayQuota is { } fullAttendance)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HrReportFullAttendanceByWeekdayQuota, fullAttendance.ToString().ToLowerInvariant());
        if (input.ExemptHireDate is { } exemptHireDate)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcExemptHireDate, exemptHireDate.ToString().ToLowerInvariant());
        if (input.ExemptLeaveDate is { } exemptLeaveDate)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcExemptLeaveDate, exemptLeaveDate.ToString().ToLowerInvariant());
        if (input.HolidaysAutoFill is { } holidaysAutoFill)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.HolidaysAutoFill, holidaysAutoFill.ToString().ToLowerInvariant());
        if (input.PublicHolidayCountsAsAttendance is { } publicHolidayCounts)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcPublicHolidayCountsAsAttendance, publicHolidayCounts.ToString().ToLowerInvariant());
        if (input.HalfDayByWorkMinutes is { } halfDayByWorkMinutes)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcHalfDayByWorkMinutes, halfDayByWorkMinutes.ToString().ToLowerInvariant());
        if (input.MultiSegmentWorkByOuterPunches is { } workByOuterPunches)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcMultiSegmentWorkByOuterPunches, workByOuterPunches.ToString().ToLowerInvariant());
        if (input.DeductRaisedLeaveFromWork is { } deductRaisedLeave)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcDeductRaisedLeaveFromWork, deductRaisedLeave.ToString().ToLowerInvariant());
        if (input.SegmentWorkByOnePunch is { } workByOnePunch)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcSegmentWorkByOnePunch, workByOnePunch.ToString().ToLowerInvariant());
        if (input.ScheduledDaysCoverWholePeriod is { } wholePeriod)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcScheduledDaysCoverWholePeriod, wholePeriod.ToString().ToLowerInvariant());
        if (input.ScheduledDaysFollowGroupPattern is { } followGroupPattern)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcScheduledDaysFollowGroupPattern, followGroupPattern.ToString().ToLowerInvariant());
        if (input.LeaveTypesCountedAsAttendance is { } creditedLeaveTypes)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendance, AttendanceCreditRule.SerializeLeaveTypes(creditedLeaveTypes));
        if (input.LeaveTypesCountedAsAttendanceGeneralHourly is { } creditedGeneralHourly)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourly, AttendanceCreditRule.SerializeLeaveTypes(creditedGeneralHourly));
        if (input.LeaveTypesCountedAsAttendanceGeneralHourlyWeekday is { } creditedGeneralHourlyWeekday)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourlyWeekday, AttendanceCreditRule.SerializeLeaveTypes(creditedGeneralHourlyWeekday));
        if (input.LeaveTypesCountedAsAttendanceHourly is { } creditedHourly)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceHourly, AttendanceCreditRule.SerializeLeaveTypes(creditedHourly));
        if (input.LeaveTypesCountedAsAttendancePiece is { } creditedPiece)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcLeaveTypesCountedAsAttendancePiece, AttendanceCreditRule.SerializeLeaveTypes(creditedPiece));
        if (input.SaturdayOvertimePayTypes is { } saturdayPayTypes)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.CalcSaturdayOvertimePayTypes, Settlement.SaturdayOvertimePayTypes.Serialize(saturdayPayTypes));
        // 旧客户端不带这个字段时保留原值；空串或空白才是清除
        if (input.HrRosterRootDepartment is { } rosterRoot)
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.ImportHrRosterRootDepartment, rosterRoot.Trim());
        // 设置不是实体，没有审计列；盖一个时间戳，工作台才能把「改过设置」也算进配置变更
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.LastChangedAtUtc, Clock.Now.ToString("O", CultureInfo.InvariantCulture));
    }

    /// <summary>折事假的第二档只填一半、没有第一档、或不比第一档高，导出时会悄悄退化成一档；这里直接拒绝。</summary>
    private void CheckLateEarlyPenaltyLadder(AttendanceSettingsDto input)
    {
        var (secondMinutes, secondDays) = (input.HrReportLateEarlyPenaltySecondThresholdMinutes, input.HrReportLateEarlyPenaltySecondDays);
        if (secondMinutes is null && secondDays is null)
            return;
        if (secondMinutes is null || secondDays is null
            || input.HrReportLateEarlyPenaltyThresholdMinutes is not { } firstMinutes || input.HrReportLateEarlyPenaltyDays is not { } firstDays
            || secondMinutes <= firstMinutes || secondDays <= firstDays)
            throw new UserFriendlyException(L["Settings:LateEarlyPenaltyLadderInvalid"]);
    }
}
