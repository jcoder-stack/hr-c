using System;
using System.Threading.Tasks;

namespace JcStack.Attendance.Timing;

/// <summary>租户时区来自 ABP 设置 Abp.Timing.TimeZone；未配置时为 UTC。排班窗口与导入时间转换共用。</summary>
public interface ITenantTimeZoneProvider
{
    Task<TimeZoneInfo> GetAsync();
}
