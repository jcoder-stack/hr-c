using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Settlement;

/// <summary>逐日明细的加班列开关：没有任何组在周期内开过加班统计时整列不出。</summary>
public static class PeriodOvertimeColumn
{
    /// <summary>周期内任一天有效的组版本开了加班统计；周期外的版本不算。</summary>
    public static async Task<bool> IsShownAsync(IAttendanceGroupRepository groups, AttendancePeriod period)
        => (await groups.GetListAsync()).Any(g => g.AnyVersionBetween(period.DateFrom, period.DateTo, v => v.OvertimeEnabled));
}
