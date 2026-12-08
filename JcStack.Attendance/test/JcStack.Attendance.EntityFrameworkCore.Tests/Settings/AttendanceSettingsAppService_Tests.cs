using System;
using System.Collections.Generic;
using System.Globalization;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Settings;
using Volo.Abp.Validation;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settings;

public class AttendanceSettingsAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAttendanceSettingsAppService _service;
    public AttendanceSettingsAppService_Tests() => _service = GetRequiredService<IAttendanceSettingsAppService>();

    [Fact]
    public async Task Update_Rejects_A_Dto_That_Omits_The_Calculation_Settings()
    {
        // DTO 不带口径初始值：漏传取整分钟或半天分界不能被当成用户意图存进去
        await Should.ThrowAsync<AbpValidationException>(() => _service.UpdateAsync(new AttendanceSettingsDto { ScheduleHorizonMonths = 2, PeriodStartDay = 26, StandardWorkdayMinutes = 480, ScheduleWindowToleranceHours = 4 }));
    }

    [Fact]
    public async Task Update_Stamps_The_Configuration_Change_Time()
    {
        var input = new AttendanceSettingsDto { ScheduleHorizonMonths = 2, PeriodStartDay = 26, StandardWorkdayMinutes = 480, ScheduleWindowToleranceHours = 4, HalfDaySplitTime = TimeSpan.FromHours(12) };
        await _service.UpdateAsync(input);
        var first = await ReadStampAsync();

        await _service.UpdateAsync(input);

        // 工作台靠这个时间戳跟上次核算比大小；只要它不往前走，第二次改设置就提示不出来
        (await ReadStampAsync()).ShouldBeGreaterThan(first);
    }

    [Fact]
    public async Task Should_Default_Makeup_Acceptance_Days_To_Null_And_Round_Trip()
    {
        (await _service.GetAsync()).MakeupAcceptanceDays.ShouldBeNull();

        var input = await _service.GetAsync();
        input.MakeupAcceptanceDays = 3;
        await _service.UpdateAsync(input);
        (await _service.GetAsync()).MakeupAcceptanceDays.ShouldBe(3);

        input.MakeupAcceptanceDays = null;
        await _service.UpdateAsync(input);
        (await _service.GetAsync()).MakeupAcceptanceDays.ShouldBeNull();
    }

    [Fact]
    public async Task Attendance_Credit_Settings_Reach_The_Summarizer_And_Survive_An_Update_That_Omits_Them()
    {
        var periods = GetRequiredService<PeriodManager>();
        var input = await _service.GetAsync();
        input.PublicHolidayCountsAsAttendance = true;
        input.LeaveTypesCountedAsAttendance = new List<LeaveType> { LeaveType.Annual };
        input.LeaveTypesCountedAsAttendanceGeneralHourly = new List<LeaveType> { LeaveType.WorkInjury };
        await _service.UpdateAsync(input);
        input.PublicHolidayCountsAsAttendance = null;
        input.LeaveTypesCountedAsAttendance = null;
        input.LeaveTypesCountedAsAttendanceGeneralHourly = null;
        await _service.UpdateAsync(input);

        var rules = await WithUnitOfWorkAsync(() => periods.GetAttendanceCreditRulesAsync());
        var rule = rules.For(null);
        rule.PublicHolidays.ShouldBeTrue(); rule.LeaveTypes.ShouldBe(new[] { LeaveType.Annual });
        rules.For(PayType.GeneralHourly).LeaveTypes.ShouldBe(new[] { LeaveType.WorkInjury });
    }

    [Fact]
    public async Task Update_Without_A_Switch_Keeps_Its_Stored_Value()
    {
        var input = await _service.GetAsync();
        input.ExemptHireDate = true;
        input.ExemptLeaveDate = true;
        input.HolidaysAutoFill = false;
        await _service.UpdateAsync(input);

        input.ExemptHireDate = null;
        input.ExemptLeaveDate = null;
        input.HolidaysAutoFill = null;
        await _service.UpdateAsync(input);
        var kept = await _service.GetAsync();
        kept.ExemptHireDate.ShouldBe(true);
        kept.ExemptLeaveDate.ShouldBe(true);
        kept.HolidaysAutoFill.ShouldBe(false);

        input.ExemptHireDate = false;
        input.ExemptLeaveDate = false;
        input.HolidaysAutoFill = true;
        await _service.UpdateAsync(input);
        input.ExemptHireDate = null;
        input.ExemptLeaveDate = null;
        input.HolidaysAutoFill = null;
        await _service.UpdateAsync(input);
        var flipped = await _service.GetAsync();
        flipped.ExemptHireDate.ShouldBe(false);
        flipped.ExemptLeaveDate.ShouldBe(false);
        flipped.HolidaysAutoFill.ShouldBe(true);
    }

    [Theory]
    [InlineData(60, 0.5, 240, null)]    // 第二档只填一半
    [InlineData(60, 0.5, null, 1.0)]
    [InlineData(null, null, 240, 1.0)]  // 没有第一档
    [InlineData(60, 0.5, 60, 1.0)]      // 门槛不高于第一档
    [InlineData(60, 0.5, 240, 0.5)]     // 天数不高于第一档
    public async Task Update_Rejects_A_Half_Configured_Late_Early_Ladder(int? firstMinutes, double? firstDays, int? secondMinutes, double? secondDays)
    {
        var input = await _service.GetAsync();
        input.HrReportLateEarlyPenaltyThresholdMinutes = firstMinutes; input.HrReportLateEarlyPenaltyDays = (decimal?)firstDays;
        input.HrReportLateEarlyPenaltySecondThresholdMinutes = secondMinutes; input.HrReportLateEarlyPenaltySecondDays = (decimal?)secondDays;

        await Should.ThrowAsync<UserFriendlyException>(() => _service.UpdateAsync(input));
        (await _service.GetAsync()).HrReportLateEarlyPenaltySecondThresholdMinutes.ShouldBeNull();
    }

    private async Task<DateTime> ReadStampAsync()
    {
        var stamped = await GetRequiredService<ISettingProvider>().GetOrNullAsync(AttendanceSettings.LastChangedAtUtc);
        DateTime.TryParse(stamped, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed).ShouldBeTrue();
        return parsed;
    }

    [Fact]
    public async Task Roster_Root_Department_Saves_Clears_And_Is_Kept_When_Omitted()
    {
        var input = await _service.GetAsync();
        (input.HrRosterRootDepartment).ShouldBeNull();

        input.HrRosterRootDepartment = " 某某公司 ";
        await _service.UpdateAsync(input);
        (await _service.GetAsync()).HrRosterRootDepartment.ShouldBe("某某公司");

        input.HrRosterRootDepartment = null;
        await _service.UpdateAsync(input);
        (await _service.GetAsync()).HrRosterRootDepartment.ShouldBe("某某公司");

        input.HrRosterRootDepartment = "";
        await _service.UpdateAsync(input);
        (await _service.GetAsync()).HrRosterRootDepartment.ShouldBeNull();
    }
}
