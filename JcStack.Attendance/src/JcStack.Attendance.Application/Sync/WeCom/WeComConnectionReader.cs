using System;
using System.Globalization;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Sync;

/// <summary>从租户设置读取企微连接；应用密钥加密存储，由设置提供者解密。</summary>
public class WeComConnectionReader : ITransientDependency
{
    private readonly ISettingProvider _settings;

    public WeComConnectionReader(ISettingProvider settings) => _settings = settings;

    /// <summary>任一项为空或同步起始日期无法解析返回 null：缺一项都连不上企微，不替管理员补默认值。</summary>
    public virtual async Task<WeComConnection?> ReadAsync()
    {
        var corpId = await ReadAsync(AttendanceSettings.WeComCorpId);
        var appSecret = await ReadAsync(AttendanceSettings.WeComAppSecret);
        var syncFrom = await ReadAsync(AttendanceSettings.WeComSyncFrom);
        if (corpId is null || appSecret is null || syncFrom is null) return null;
        if (!DateOnly.TryParseExact(syncFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)) return null;
        return new WeComConnection(corpId, appSecret, from);
    }

    /// <summary>周期全量同步的假勤范围（周期前后各几个月）。库里的值读不懂时只同步当月，不替管理员把范围放宽。</summary>
    public virtual async Task<int> ReadApprovalMonthsAroundAsync()
        => int.TryParse(await ReadAsync(AttendanceSettings.WeComApprovalMonthsAround), out var months) && months is >= 0 and <= AttendanceConsts.MaxWeComApprovalMonthsAround ? months : 0;

    private async Task<string?> ReadAsync(string name)
        => await _settings.GetOrNullAsync(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
