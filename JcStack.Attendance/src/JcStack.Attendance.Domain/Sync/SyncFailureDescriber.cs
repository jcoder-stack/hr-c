using System;
using System.Threading.Tasks;
using JcStack.Attendance.Localization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Localization;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Sync;

/// <summary>把同步、推送等后台运行失败的异常写成运行记录里给 HR 看的一句话。</summary>
public class SyncFailureDescriber : ITransientDependency
{
    private readonly ISettingProvider _settingProvider;
    private readonly IStringLocalizer<AttendanceResource> _localizer;
    private readonly ILogger<SyncFailureDescriber> _logger;

    public SyncFailureDescriber(ISettingProvider settingProvider, IStringLocalizer<AttendanceResource> localizer, ILogger<SyncFailureDescriber> logger)
    {
        _settingProvider = settingProvider; _localizer = localizer; _logger = logger;
    }

    /// <summary>业务异常按本地化文本给 HR 看（占位符用异常数据填上）；其他异常只写日志，运行记录里给一句不含内部细节的话。</summary>
    /// <param name="systemErrorText">非业务异常时记录里的那句话；为 null 时用同步的说法。</param>
    public virtual async Task<string> DescribeAsync(Exception ex, string logMessage, string? systemErrorText = null)
    {
        if (ex is BusinessException { Code: { } code } business)
        {
            // 后台 job 没有请求文化，不指定会落到资源的默认语言（英文）；按租户默认语言出文本
            var language = await _settingProvider.GetOrNullAsync(LocalizationSettingNames.DefaultLanguage);
            using (CultureHelper.Use(string.IsNullOrWhiteSpace(language) ? "zh-Hans" : language))
            {
                var text = _localizer[code].Value;
                foreach (var key in business.Data.Keys) text = text.Replace("{" + key + "}", business.Data[key]?.ToString());
                return text;
            }
        }
        _logger.LogError(ex, "{LogMessage}", logMessage);
        return systemErrorText ?? "同步时发生系统错误，详见服务器日志";
    }
}
