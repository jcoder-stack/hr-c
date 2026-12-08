using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Sync;

public class EmployeeSyncEligibility_Tests
{
    private const string Configured = "2026-01-01";

    private static DateOnly? Date(string? value) => value is null ? null : DateOnly.Parse(value);

    private static (EmployeeSyncBlock Block, DateOnly? From, DateOnly? To) Evaluate(bool configured, string? syncFrom, string? account, string? leaveDate, bool closed, string today)
        => EmployeeSyncEligibility.Evaluate(configured, Date(syncFrom), account, Date(leaveDate),
            new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), closed, DateOnly.Parse(today));

    [Theory]
    [InlineData(false, Configured, "a", null, false, "2026-10-15", EmployeeSyncBlock.NotConfigured)]
    // 没填开始同步日期也算没配：不替业务方选一个起点
    [InlineData(true, null, "a", null, false, "2026-10-15", EmployeeSyncBlock.NotConfigured)]
    [InlineData(true, Configured, null, null, false, "2026-10-15", EmployeeSyncBlock.NotBound)]
    [InlineData(true, Configured, "", null, false, "2026-10-15", EmployeeSyncBlock.NotBound)]
    [InlineData(true, Configured, "a", "2026-10-14", false, "2026-10-15", EmployeeSyncBlock.Left)]
    [InlineData(true, Configured, "a", null, true, "2026-11-05", EmployeeSyncBlock.PeriodClosed)]
    [InlineData(true, "2026-11-01", "a", null, false, "2026-11-05", EmployeeSyncBlock.BeforeSyncFrom)]
    [InlineData(true, Configured, "a", null, false, "2026-09-20", EmployeeSyncBlock.PeriodNotStarted)]
    // 周期已开始，但开始同步日期还没到：起点会晚于终点，没有可同步的日子
    [InlineData(true, "2026-10-20", "a", null, false, "2026-10-15", EmployeeSyncBlock.BeforeSyncFrom)]
    // 判断有先后：同时满足时报排在前面的原因
    [InlineData(false, null, null, "2026-10-14", true, "2026-10-15", EmployeeSyncBlock.NotConfigured)]
    [InlineData(true, Configured, null, "2026-10-14", true, "2026-10-15", EmployeeSyncBlock.NotBound)]
    [InlineData(true, Configured, "a", "2026-10-14", true, "2026-10-15", EmployeeSyncBlock.Left)]
    [InlineData(true, "2026-11-01", "a", null, true, "2026-11-05", EmployeeSyncBlock.PeriodClosed)]
    [InlineData(true, "2026-11-01", "a", null, false, "2026-09-20", EmployeeSyncBlock.BeforeSyncFrom)]
    public void Blocked_with_the_first_matching_reason_and_no_range(bool configured, string? syncFrom, string? account, string? leaveDate, bool closed, string today, EmployeeSyncBlock expected)
    {
        var result = Evaluate(configured, syncFrom, account, leaveDate, closed, today);

        result.ShouldBe((expected, (DateOnly?)null, (DateOnly?)null));
    }

    [Theory]
    // 离职日在今天或以后：账号还在企微
    [InlineData(Configured, "2026-10-15", "2026-10-15", "2026-10-01", "2026-10-15")]
    [InlineData(Configured, "2026-10-20", "2026-10-15", "2026-10-01", "2026-10-15")]
    // 起点不早于开始同步日期
    [InlineData("2026-10-10", null, "2026-11-05", "2026-10-10", "2026-10-31")]
    // 周期今天才开始
    [InlineData(Configured, null, "2026-10-01", "2026-10-01", "2026-10-01")]
    // 周期已结束：终点是周期结束日，不是今天
    [InlineData(Configured, null, "2026-11-05", "2026-10-01", "2026-10-31")]
    public void Range_is_the_period_limited_by_sync_start_and_today(string syncFrom, string? leaveDate, string today, string from, string to)
    {
        var result = Evaluate(true, syncFrom, "a", leaveDate, false, today);

        result.ShouldBe((EmployeeSyncBlock.None, Date(from), Date(to)));
    }

    [Theory]
    // 只同步中间几天
    [InlineData("2026-10-08", "2026-10-10", "2026-10-08", "2026-10-10")]
    // 省掉的一端取可同步范围的那一端
    [InlineData(null, "2026-10-10", "2026-10-01", "2026-10-10")]
    [InlineData("2026-10-08", null, "2026-10-08", "2026-10-15")]
    [InlineData(null, null, "2026-10-01", "2026-10-15")]
    // 超出可同步范围、起点晚于终点：拒绝，不悄悄裁剪
    [InlineData("2026-09-30", "2026-10-10", null, null)]
    [InlineData("2026-10-08", "2026-10-16", null, null)]
    [InlineData("2026-10-10", "2026-10-08", null, null)]
    public void Chosen_days_must_stay_inside_the_syncable_range(string? from, string? to, string? expectedFrom, string? expectedTo)
    {
        var allowed = (Date("2026-10-01")!.Value, Date("2026-10-15")!.Value);

        if (expectedFrom == null)
            Should.Throw<BusinessException>(() => EmployeeSyncEligibility.Narrow(allowed, Date(from), Date(to))).Code.ShouldBe(AttendanceErrorCodes.EmployeeSyncRangeOutside);
        else
            EmployeeSyncEligibility.Narrow(allowed, Date(from), Date(to)).ShouldBe((Date(expectedFrom)!.Value, Date(expectedTo)!.Value));
    }
}
