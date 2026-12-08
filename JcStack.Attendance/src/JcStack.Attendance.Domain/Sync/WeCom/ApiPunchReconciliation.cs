using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

/// <param name="Removable">这次要从核算移除的卡。</param>
/// <param name="NoReportEmployees">有卡接口没返回、但这次范围内一行日报都没有的人：更像接口或账号的问题，这些卡先留着。</param>
public sealed record ApiPunchReconciliation(IReadOnlyList<ApiSyncedPunch> Removable, IReadOnlyList<Guid> NoReportEmployees)
{
    /// <summary>
    /// 接口写入的卡里，这次接口结果没有的就该移除。日报未生成的日子不判：日报次日早晨才生成。
    /// 已封账的不动；前一天封账也不动，那张卡可能是封账周期最后一晚的下班卡。HR 作废过的卡留着，纠正记录要靠它对上。
    /// </summary>
    /// <param name="stored">接口查询窗口内这些人接口写入的卡。</param>
    /// <param name="fromApi">这次接口结果里、日报有这一天的卡（员工 + 分钟）。</param>
    /// <param name="observedDays">日报已生成的日子；不在里面的日子不判。</param>
    public static ApiPunchReconciliation Plan(IReadOnlyList<ApiSyncedPunch> stored, IReadOnlySet<(Guid EmployeeId, DateTime PunchUtc)> fromApi,
        IReadOnlySet<Guid> employeesWithReports, IReadOnlySet<Guid> voidedPunchIds, IReadOnlySet<string> voidedExternalIds,
        IReadOnlyList<ClosedRange> closed, IReadOnlySet<DateOnly> observedDays, TimeZoneInfo tz)
    {
        var removable = new List<ApiSyncedPunch>();
        var noReport = new HashSet<Guid>();
        foreach (var punch in stored)
        {
            if (fromApi.Contains((punch.EmployeeId, punch.PunchTimeUtc))) continue;
            var date = LocalTime.ToLocalDate(punch.PunchTimeUtc, tz);
            if (!observedDays.Contains(date) || closed.FirstIntersecting(date.AddDays(-1), date) != null) continue;
            if (voidedPunchIds.Contains(punch.Id) || voidedExternalIds.Contains(punch.ExternalRecordId)) continue;
            if (employeesWithReports.Contains(punch.EmployeeId)) removable.Add(punch);
            else noReport.Add(punch.EmployeeId);
        }
        return new ApiPunchReconciliation(removable, noReport.ToList());
    }
}
