using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Settlement;

/// <summary>某人某天一张企微有、系统里没有的卡，租户本地时间。</summary>
public sealed record WeComUnwrittenPunchTime(Guid EmployeeId, DateOnly Date, DateTime TimeLocal);

/// <summary>一个周期里企微有、系统里没有的卡，按时刻升序；封账的周期为空。</summary>
public class WeComUnwrittenPunchReader : ITransientDependency
{
    private readonly IWeComUnwrittenPunchRepository _unwritten;
    private readonly IPunchRecordRepository _punches;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public WeComUnwrittenPunchReader(IWeComUnwrittenPunchRepository unwritten, IPunchRecordRepository punches, ITenantTimeZoneProvider tenantTimeZone)
    {
        _unwritten = unwritten; _punches = punches; _tenantTimeZone = tenantTimeZone;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<List<WeComUnwrittenPunchTime>> GetAsync(AttendancePeriod period, IReadOnlyCollection<Guid> employeeIds)
    {
        if (period.IsClosed) return new List<WeComUnwrittenPunchTime>();
        var rows = await _unwritten.GetListAsync(employeeIds, period.DateFrom, period.DateTo);
        if (rows.Count == 0) return new List<WeComUnwrittenPunchTime>();

        // 同步之后这张卡可能又从文件导入或补卡进来；被作废的卡也是系统里有的，不能再提示「没写入」
        var existing = await _punches.GetExistingMinutesAsync(rows.Select(r => r.EmployeeId).ToHashSet(), rows.Min(r => r.PunchTimeUtc), rows.Max(r => r.PunchTimeUtc).AddMinutes(1));
        var tz = await _tenantTimeZone.GetAsync();
        return rows.Where(r => !existing.TryGetValue(r.EmployeeId, out var minutes) || !minutes.Contains(r.PunchTimeUtc))
            .OrderBy(r => r.PunchTimeUtc)
            .Select(r => new WeComUnwrittenPunchTime(r.EmployeeId, r.Date, LocalTime.ToLocal(r.PunchTimeUtc, tz))).ToList();
    }
}
