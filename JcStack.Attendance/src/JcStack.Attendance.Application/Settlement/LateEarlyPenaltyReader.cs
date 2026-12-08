using System.Globalization;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settlement;

/// <summary>四张 HR 版式表与个人页数字卡共用的迟到早退累计折事假规则；第一档两项设置没有都填就是 null，即没有这条规则。</summary>
public class LateEarlyPenaltyReader : ITransientDependency
{
    private readonly ISettingProvider _settings;

    public LateEarlyPenaltyReader(ISettingProvider settings) => _settings = settings;

    public virtual async Task<LateEarlyPenalty?> GetAsync()
        => LateEarlyPenalty.From(
            await ReadMinutesAsync(AttendanceSettings.HrReportLateEarlyPenaltyThresholdMinutes),
            await ReadDaysAsync(AttendanceSettings.HrReportLateEarlyPenaltyDays),
            await ReadMinutesAsync(AttendanceSettings.HrReportLateEarlyPenaltySecondThresholdMinutes),
            await ReadDaysAsync(AttendanceSettings.HrReportLateEarlyPenaltySecondDays));

    private async Task<int?> ReadMinutesAsync(string name)
        => int.TryParse(await _settings.GetOrNullAsync(name), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ? minutes : null;

    private async Task<decimal?> ReadDaysAsync(string name)
        => decimal.TryParse(await _settings.GetOrNullAsync(name), NumberStyles.Number, CultureInfo.InvariantCulture, out var days) ? days : null;
}
