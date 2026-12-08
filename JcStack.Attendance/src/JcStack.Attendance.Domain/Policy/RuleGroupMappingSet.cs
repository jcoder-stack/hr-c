using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Policy;

public enum MappingOutcome
{
    Mapped,
    /// <summary>登记为「忽略」。</summary>
    Ignored,
    /// <summary>当天没有有效登记。</summary>
    Unregistered
}

public readonly record struct MappingResult(MappingOutcome Outcome, Guid? GroupId);

/// <summary>某次巡检/导入内的规则对应表快照，按日期把规则名解析到考勤组；完整名称登记优先于去括号键。
/// 名称当天没有登记时，再看同一个企微规则 id 用过的其他名字：企微改规则名后 id 不变，沿用改名前的登记，不必等 HR 补登记。
/// 名称有登记就以名称为准——对应表是 HR 亲手登记、看得见的，id 只兜底。</summary>
public sealed class RuleGroupMappingSet
{
    private readonly Dictionary<string, List<RuleGroupMapping>> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<RuleGroupMapping>> _byKey = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, List<string>> _sameRule = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 企微规则从这天起才决定考勤组，之前的日子只按花名册等其他来源；为空即不限制。
    /// 对应表的生效日同时管花名册组名与企微规则名，两者起用的月份不同时靠它分开。
    /// </summary>
    public DateOnly? WeComRuleFrom { get; }

    /// <param name="ruleIdNames">观测到的（企微规则 id，规则名）组合；同一个 id 下的名字互为改名前后的名字。</param>
    public RuleGroupMappingSet(IEnumerable<RuleGroupMapping> mappings, IEnumerable<(long RuleId, string RuleName)>? ruleIdNames = null, DateOnly? weComRuleFrom = null)
    {
        WeComRuleFrom = weComRuleFrom;
        foreach (var sameId in (ruleIdNames ?? []).GroupBy(x => x.RuleId))
        {
            var names = sameId.Select(x => x.RuleName.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            if (names.Count < 2) continue;
            foreach (var name in names)
            {
                if (!_sameRule.TryGetValue(name, out var others)) _sameRule[name] = others = new List<string>();
                others.AddRange(names.Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase) && !others.Contains(n, StringComparer.OrdinalIgnoreCase)));
            }
        }

        foreach (var mapping in mappings)
        {
            var index = mapping.IsExact ? _exact : _byKey;
            var name = mapping.IsExact ? mapping.Name.Trim() : mapping.NameKey;
            if (!index.TryGetValue(name, out var rows)) index[name] = rows = new List<RuleGroupMapping>();
            rows.Add(mapping);
        }
    }

    public MappingResult Resolve(string? ruleName, DateOnly date)
    {
        if (string.IsNullOrWhiteSpace(ruleName))
            return new MappingResult(MappingOutcome.Unregistered, null);

        var hit = FindByName(ruleName, date)
                  ?? _sameRule.GetValueOrDefault(ruleName.Trim(), []).Select(other => FindByName(other, date)).FirstOrDefault(m => m != null);
        if (hit == null) return new MappingResult(MappingOutcome.Unregistered, null);
        return hit.AttendanceGroupId is { } groupId
            ? new MappingResult(MappingOutcome.Mapped, groupId)
            : new MappingResult(MappingOutcome.Ignored, null);
    }

    /// <summary>这个规则名的解析结果可能变化的日子（相关登记的生效日与失效次日），升序；两个相邻变化日之间 <see cref="Resolve"/> 的结果不变。</summary>
    public IReadOnlyList<DateOnly> ChangeDates(string? ruleName)
    {
        if (string.IsNullOrWhiteSpace(ruleName)) return Array.Empty<DateOnly>();
        var rows = _sameRule.GetValueOrDefault(ruleName.Trim(), []).Prepend(ruleName)
            .SelectMany(n => _exact.GetValueOrDefault(n.Trim(), []).Concat(_byKey.GetValueOrDefault(RuleNameKey.Normalize(n), [])));
        return rows.SelectMany(r => r.EffectiveTo is { } to && to < DateOnly.MaxValue ? new[] { r.EffectiveFrom, to.AddDays(1) } : new[] { r.EffectiveFrom })
            .Distinct().Order().ToList();
    }

    private RuleGroupMapping? FindByName(string ruleName, DateOnly date)
        => Find(_exact, ruleName.Trim(), date) ?? Find(_byKey, RuleNameKey.Normalize(ruleName), date);

    // 同名区间不重叠由登记时保证；万一存量数据重叠，取生效日最晚的一条，结果才是确定的
    private static RuleGroupMapping? Find(Dictionary<string, List<RuleGroupMapping>> index, string name, DateOnly date)
        => index.TryGetValue(name, out var rows)
            ? rows.Where(r => r.IsActiveOn(date)).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault()
            : null;
}
