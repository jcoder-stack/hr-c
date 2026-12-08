using System;
using System.Globalization;
using System.Threading;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Settings;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Services;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Policy;

/// <summary>企微规则名与花名册组名按日期对应到考勤组：周期巡检、导入报告与分配生成共用同一张规则对应表，避免几处判断分叉。</summary>
public class RuleNameMatcher : DomainService, ITransientDependency
{
    private readonly IRuleGroupMappingRepository _mappings;

    private readonly IEmployeeRuleSpanRepository _spans;

    private readonly ISettingProvider _settings;

    public RuleNameMatcher(IRuleGroupMappingRepository mappings, IEmployeeRuleSpanRepository spans, ISettingProvider settings)
    {
        _mappings = mappings;
        _spans = spans;
        _settings = settings;
    }

    /// <summary>加载规则对应表快照，按日期解析规则名；调用方在一次巡检/导入里只取一次。</summary>
    public virtual async Task<RuleGroupMappingSet> LoadAsync(CancellationToken cancellationToken = default)
        => new(await _mappings.GetListAsync(cancellationToken), await _spans.GetRuleIdNamesAsync(cancellationToken), await WeComRuleFromAsync());

    /// <summary>企微规则分配起始日；未设置或无法解析都按不限制。</summary>
    public virtual async Task<DateOnly?> WeComRuleFromAsync()
        => DateOnly.TryParseExact(await _settings.GetOrNullAsync(AttendanceSettings.WeComRuleAssignmentFrom), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : null;
}
