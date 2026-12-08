using System;
using Volo.Abp.Caching;

namespace JcStack.Attendance.Settlement;

/// <summary>工作台首访自举巡检时写下的短时标记，键为周期编码；只表示「刚排过一次，先别再排」，本身不携带状态。</summary>
[Serializable]
[CacheName("Attendance:PeriodInspectionPending")]
public class PeriodInspectionPendingItem
{
}
