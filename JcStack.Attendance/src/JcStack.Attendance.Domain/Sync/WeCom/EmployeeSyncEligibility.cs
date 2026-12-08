using System;
using Volo.Abp;

namespace JcStack.Attendance.Sync;

/// <summary>某员工在某周期能否按人同步，能的话同步哪几天。</summary>
public static class EmployeeSyncEligibility
{
    /// <summary>挡住时返回第一个命中的原因、范围为空；否则范围是周期，起点不早于开始同步日期，终点不晚于今天。</summary>
    public static (EmployeeSyncBlock Block, DateOnly? From, DateOnly? To) Evaluate(bool configured, DateOnly? syncFrom, string? account, DateOnly? leaveDate,
        DateOnly periodFrom, DateOnly periodTo, bool periodClosed, DateOnly today)
    {
        if (!configured || syncFrom is not { } start) return Blocked(EmployeeSyncBlock.NotConfigured);
        if (string.IsNullOrEmpty(account)) return Blocked(EmployeeSyncBlock.NotBound);
        // 离职当天账号还在企微，当天仍能同步
        if (leaveDate < today) return Blocked(EmployeeSyncBlock.Left);
        if (periodClosed) return Blocked(EmployeeSyncBlock.PeriodClosed);
        if (periodTo < start) return Blocked(EmployeeSyncBlock.BeforeSyncFrom);
        if (periodFrom > today) return Blocked(EmployeeSyncBlock.PeriodNotStarted);

        var from = periodFrom > start ? periodFrom : start;
        var to = periodTo < today ? periodTo : today;
        // 周期已开始而开始同步日期还没到
        return from > to ? Blocked(EmployeeSyncBlock.BeforeSyncFrom) : (EmployeeSyncBlock.None, from, to);
    }

    /// <summary>只同步其中几天：起止日期各自可省，省掉的一端取可同步范围的那一端；超出范围或起点晚于终点一律拒绝，不悄悄裁剪。</summary>
    public static (DateOnly From, DateOnly To) Narrow((DateOnly From, DateOnly To) allowed, DateOnly? from, DateOnly? to)
    {
        var range = (From: from ?? allowed.From, To: to ?? allowed.To);
        if (range.From < allowed.From || range.To > allowed.To || range.From > range.To)
            throw new BusinessException(AttendanceErrorCodes.EmployeeSyncRangeOutside)
                .WithData("From", allowed.From.ToString("yyyy-MM-dd")).WithData("To", allowed.To.ToString("yyyy-MM-dd"));
        return range;
    }

    private static (EmployeeSyncBlock, DateOnly?, DateOnly?) Blocked(EmployeeSyncBlock block) => (block, null, null);
}
