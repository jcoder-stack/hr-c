using System;
using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Settlement;

/// <summary>取考勤配置（班次、考勤组、节假日、假期口径、分配与排班例外、租户设置）最近一次变更的时间，为空表示还没有任何配置。</summary>
public interface IConfigurationChangeTracker
{
    Task<DateTime?> GetLastChangedAtAsync(CancellationToken cancellationToken = default);
}
