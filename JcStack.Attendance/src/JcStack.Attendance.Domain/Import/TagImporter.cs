using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

public class TagImportPlan
{
    public List<ImportOutcome> Outcomes { get; } = new();

    /// <summary>进出过标签的员工：导入后按他们对账标签规则。</summary>
    public HashSet<Guid> ReconcileEmployeeIds { get; } = new();
}

/// <summary>企微标签导出是 WeCom 来源标签的全量快照：文件里的标签成员以文件为准，文件里没有的企微标签停用（仍有生效规则指向的保留原样）；手工标签不动。
/// 同名手工标签没有生效规则时接管；仍有生效规则的不接管，否则接管时移除的手工成员（尤其部门成员）会让这些规则悄悄换一批人。
/// 导出不带 tagid，标签按名称认。成员直接写成员表，不经 <see cref="EmployeeTagManager"/>——那里拦的是人工编辑企微标签，导入正是企微标签唯一的写入方。</summary>
public class TagImporter : DomainService
{
    private readonly IEmployeeTagRepository _tags;
    private readonly IEmployeeTagMemberRepository _members;
    private readonly IEmployeeRepository _employees;
    private readonly EmployeeTagMemberResolver _resolver;
    private readonly IAssignmentRuleRepository _rules;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public TagImporter(IEmployeeTagRepository tags, IEmployeeTagMemberRepository members, IEmployeeRepository employees,
        EmployeeTagMemberResolver resolver, IAssignmentRuleRepository rules, ITenantTimeZoneProvider tenantTimeZone)
    {
        _tags = tags; _members = members; _employees = employees; _resolver = resolver; _rules = rules; _tenantTimeZone = tenantTimeZone;
    }

    public virtual async Task<TagImportPlan> RunAsync(TagParseResult parsed, bool dryRun)
    {
        var plan = new TagImportPlan();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, null, e.EmployeeExternalId, e.Message));

        var memberRows = parsed.Rows.Where(r => r.Type == TagMemberType.Employee).ToList();
        var byAccount = await LookupAsync(memberRows.Select(r => r.Id).Distinct().ToList());

        // 文件里出现过的标签都保留，哪怕成员全是未建档账号或部门：它在企微里还在
        var desired = parsed.Rows.Select(r => r.TagName).Distinct(StringComparer.Ordinal)
            .ToDictionary(n => n, _ => new HashSet<Guid>(), StringComparer.Ordinal);
        foreach (var row in memberRows)
            if (byAccount.TryGetValue(row.Id, out var employeeId)) desired[row.TagName].Add(employeeId);

        var tags = (await _tags.GetListByKeywordAsync(null)).ToDictionary(t => t.Name, StringComparer.Ordinal);
        var membersByTag = (await _members.GetListByTagsAsync(tags.Values.Select(t => t.Id).ToList())).ToLookup(m => m.TagId);

        var manualInUse = await CountLiveRulesAsync(desired.Keys.Where(n => tags.TryGetValue(n, out var t) && t.Source == TagSource.Manual).Select(n => tags[n].Id).ToList());
        var notAdopted = new HashSet<string>(StringComparer.Ordinal);
        var added = new HashSet<(string Tag, Guid Employee)>();
        var removed = new List<EmployeeTagMember>();
        var insertTags = new List<EmployeeTag>();
        var updateTags = new List<EmployeeTag>();
        var insertMembers = new List<EmployeeTagMember>();

        foreach (var (name, want) in desired.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            tags.TryGetValue(name, out var tag);
            if (tag?.Source == TagSource.Manual && manualInUse.GetValueOrDefault(tag.Id) is var inUse and > 0)
            {
                plan.Outcomes.Add(TagOutcome(name,
                    $"手工标签 {name} 与企微标签同名，但仍有 {inUse} 条生效中的规则在用，本次不接管；请先处理这些规则，或把手工标签改名后再导入"));
                notAdopted.Add(name);
                continue;
            }
            var current = tag == null ? new List<EmployeeTagMember>() : membersByTag[tag.Id].ToList();
            var remove = current.Where(m => m.EmployeeId is not { } id || !want.Contains(id)).ToList();
            var have = current.Select(m => m.EmployeeId).OfType<Guid>().ToHashSet();
            var add = want.Where(id => !have.Contains(id)).ToList();

            var notes = new List<string>();
            if (tag == null) notes.Add("新建企微标签");
            else
            {
                if (tag.Source == TagSource.Manual) notes.Add("接管同名手工标签");
                if (!tag.IsActive) notes.Add("重新启用");
            }
            if (notes.Count == 0 && add.Count == 0 && remove.Count == 0) continue;

            notes.Add($"成员 +{add.Count} / −{remove.Count}");
            var message = string.Join("；", notes);
            if (tag?.Source == TagSource.Manual && remove.Count > 0) message += await RuleImpactAsync(tag.Id);
            plan.Outcomes.Add(TagOutcome(name, message));
            if (tag?.Source == TagSource.Manual) plan.Outcomes.AddRange(await DescribeRemovedAsync(name, remove));
            foreach (var id in add) added.Add((name, id));
            plan.ReconcileEmployeeIds.UnionWith(add);
            removed.AddRange(remove);

            // 干跑也会提交 UoW，已跟踪实体上的改动会被保存，所以只在实跑时修改
            if (dryRun) continue;
            if (tag == null)
            {
                tag = new EmployeeTag(GuidGenerator.Create(), CurrentTenant.Id, name, TagSource.WeCom);
                insertTags.Add(tag);
            }
            else
            {
                if (tag.Source == TagSource.Manual) tag.AdoptFromWeCom();
                tag.SetActive(true);
                updateTags.Add(tag);
            }
            var tagId = tag.Id;
            insertMembers.AddRange(add.Select(id => EmployeeTagMember.ForEmployee(GuidGenerator.Create(), CurrentTenant.Id, tagId, id)));
        }

        var missing = tags.Values.Where(t => t.Source == TagSource.WeCom && t.IsActive && !desired.ContainsKey(t.Name)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        // 解析失败的行里可能正是这些标签；空文件多半是导错了表。两种情况都不能当成「企微里已删除」
        if (missing.Count > 0 && (parsed.Errors.Count > 0 || parsed.Rows.Count == 0))
        {
            plan.Outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null, "文件有无法解析的行或没有可识别的标签行，本次不停用任何企微标签"));
            missing.Clear();
        }
        var liveRules = await CountLiveRulesAsync(missing.Select(t => t.Id).ToList());
        foreach (var tag in missing)
        {
            // 与手工停用同一口径：成员解析不看停用，规则还在就会照常出分配；清空成员则会让这些规则一下子不管任何人。
            // 企微删标签不等于 HR 决定了这群人归谁，交给 HR 先处理规则
            if (liveRules.GetValueOrDefault(tag.Id) is var live and > 0)
            {
                plan.Outcomes.Add(TagOutcome(tag.Name,
                    $"企微里已没有标签 {tag.Name}，但仍有 {live} 条生效中的规则指向它，本次保留原样；请先把规则改指向别的标签或设好失效日，再重导"));
                continue;
            }
            var current = membersByTag[tag.Id].ToList();
            plan.Outcomes.Add(TagOutcome(tag.Name, $"文件中没有此标签：停用并清空 {current.Count} 条成员" + await RuleImpactAsync(tag.Id)));
            removed.AddRange(current);
            if (dryRun) continue;
            tag.SetActive(false);
            updateTags.Add(tag);
        }

        // 部门成员行要展开成人才知道谁受影响
        plan.ReconcileEmployeeIds.UnionWith((await _resolver.ExpandAsync(removed)).Select(e => e.Id));
        AddRowOutcomes(plan, parsed.Rows, byAccount, added, notAdopted);

        if (!dryRun)
        {
            if (removed.Count > 0) await _members.DeleteManyAsync(removed);
            if (insertTags.Count > 0) await _tags.InsertManyAsync(insertTags);
            if (updateTags.Count > 0) await _tags.UpdateManyAsync(updateTags);
            if (insertMembers.Count > 0) await _members.InsertManyAsync(insertMembers);
        }
        return plan;
    }

    private async Task<Dictionary<string, Guid>> LookupAsync(IReadOnlyCollection<string> accounts)
    {
        var byAccount = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (accounts.Count == 0) return byAccount;
        foreach (var employee in await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, accounts))
            foreach (var ext in employee.ExternalIds.Where(x => x.Provider == ExternalIdProvider.WeCom))
                byAccount[ext.Value] = employee.Id;
        return byAccount;
    }

    private async Task<Dictionary<Guid, int>> CountLiveRulesAsync(IReadOnlyCollection<Guid> tagIds)
    {
        if (tagIds.Count == 0) return new Dictionary<Guid, int>();
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        return (await _rules.GetListByTagIdsAsync(tagIds))
            .Where(r => r.IsInEffectOnOrAfter(today))
            .GroupBy(r => r.TagId!.Value).ToDictionary(g => g.Key, g => g.Count());
    }

    private async Task<string> RuleImpactAsync(Guid tagId)
    {
        var count = await _rules.GetCountByTagAsync(tagId);
        return count > 0 ? $"；名下 {count} 条标签规则的分配将随成员变化调整" : string.Empty;
    }

    /// <summary>一行可能拆成几个标签。企微导出会重复同一账号同一标签，每个（标签, 员工）只归第一次出现的行：
    /// 全被前面的行认领过的算文件内重复；否则只要本行认领的配对里有新加的人，这一行就算更新，同行里未接管的标签仍写进消息。</summary>
    private static void AddRowOutcomes(TagImportPlan plan, IReadOnlyList<TagRow> rows, IReadOnlyDictionary<string, Guid> byAccount, IReadOnlySet<(string Tag, Guid Employee)> added,
        IReadOnlySet<string> notAdopted)
    {
        var claimedBy = new Dictionary<(string Tag, Guid Employee), int>();
        foreach (var group in rows.GroupBy(r => r.RowNo).OrderBy(g => g.Key))
        {
            var first = group.First();
            var tagNames = TextClip.Clip(string.Join("；", group.Select(r => r.TagName)), AttendanceConsts.MaxExternalRecordIdLength);
            if (first.Type == TagMemberType.Department)
            {
                plan.Outcomes.Add(new ImportOutcome(first.RowNo, ImportAction.Skipped, tagNames, null,
                    $"部门成员（企微部门 ID {first.Id}）暂不支持：系统部门由花名册建立，没有企微部门 ID 可对应", ForceReport: true, SkipReason: ImportSkipReason.UnsupportedTagMemberType));
                continue;
            }
            if (!byAccount.TryGetValue(first.Id, out var employeeId))
            {
                plan.Outcomes.Add(new ImportOutcome(first.RowNo, ImportAction.Skipped, tagNames, first.Id, "账号未在花名册", ForceReport: true, SkipReason: ImportSkipReason.AccountNotInRoster));
                continue;
            }
            var pairs = group.Select(r => (r.TagName, employeeId)).Distinct().ToList();
            var claimed = pairs.Where(p => claimedBy.TryAdd(p, first.RowNo)).ToList();
            var blocked = claimed.Select(p => p.TagName).Where(notAdopted.Contains).Distinct().ToList();
            var blockedNote = $"标签 {string.Join("、", blocked)} 未导入：与仍有生效规则的手工标签同名，本次不接管";
            if (claimed.Count == 0)
                plan.Outcomes.Add(new ImportOutcome(first.RowNo, ImportAction.Skipped, tagNames, first.Id, $"与第 {claimedBy[pairs[0]]} 行重复", SkipReason: ImportSkipReason.DuplicateInFile));
            else if (claimed.Any(added.Contains))
                plan.Outcomes.Add(blocked.Count > 0
                    ? new ImportOutcome(first.RowNo, ImportAction.Updated, tagNames, first.Id, blockedNote, ForceReport: true)
                    : new ImportOutcome(first.RowNo, ImportAction.Updated, tagNames, first.Id, null));
            else if (blocked.Count > 0)
                plan.Outcomes.Add(new ImportOutcome(first.RowNo, ImportAction.Skipped, tagNames, first.Id,
                    blockedNote, ForceReport: true, SkipReason: ImportSkipReason.ManualTagNotAdopted));
            else
                plan.Outcomes.Add(new ImportOutcome(first.RowNo, ImportAction.Skipped, tagNames, first.Id, "无变化", SkipReason: ImportSkipReason.NoChange));
        }
    }

    private async Task<List<ImportOutcome>> DescribeRemovedAsync(string tagName, IReadOnlyCollection<EmployeeTagMember> removed)
    {
        var outcomes = new List<ImportOutcome>();
        var ids = removed.Select(m => m.EmployeeId).OfType<Guid>().ToList();
        if (ids.Count > 0)
            foreach (var employee in await _employees.GetListByIdsAsync(ids, includeDetails: true))
            {
                var account = employee.ExternalIds.FirstOrDefault(x => x.Provider == ExternalIdProvider.WeCom)?.Value;
                outcomes.Add(new ImportOutcome(0, ImportAction.Warning, tagName, account, "接管后不在企微标签中，移出"));
            }
        var departments = removed.Count(m => m.DepartmentId != null);
        if (departments > 0)
            outcomes.Add(new ImportOutcome(0, ImportAction.Warning, tagName, null, $"接管后移除 {departments} 条部门成员：企微标签导入只认具体成员"));
        return outcomes;
    }

    private static ImportOutcome TagOutcome(string tagName, string message) => new(0, ImportAction.Warning, tagName, null, message);
}
