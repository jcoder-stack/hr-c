using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Policy;

[Authorize(AttendancePermissions.RuleMappings.Default)]
public class RuleGroupMappingAppService : AttendanceAppService, IRuleGroupMappingAppService
{
    private readonly IRuleGroupMappingRepository _repository;
    private readonly RuleGroupMappingManager _manager;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeRuleSpanRepository _spans;
    private readonly RuleNameMatcher _ruleNames;
    private readonly WeComRuleAssignmentWriter _writer;
    private readonly ConfigChangeRecalculationPlanner _planner;
    private readonly IClosedPeriodGuard _closed;
    private readonly ISettingManager _settingManager;

    public RuleGroupMappingAppService(IRuleGroupMappingRepository repository, RuleGroupMappingManager manager, IAttendanceGroupRepository groups,
        IEmployeeRuleSpanRepository spans, RuleNameMatcher ruleNames, WeComRuleAssignmentWriter writer, ConfigChangeRecalculationPlanner planner,
        IClosedPeriodGuard closed, ISettingManager settingManager)
    {
        _repository = repository; _manager = manager; _groups = groups; _spans = spans; _ruleNames = ruleNames; _writer = writer; _planner = planner; _closed = closed;
        _settingManager = settingManager;
    }

    public virtual async Task<RuleMappingSettingsDto> GetSettingsAsync()
        => new() { WeComRuleFrom = await _ruleNames.WeComRuleFromAsync() };

    [Authorize(AttendancePermissions.RuleMappings.Update)]
    public virtual async Task<ListResultDto<SkippedPeriodDto>> UpdateSettingsAsync(RuleMappingSettingsDto input)
    {
        if (await _ruleNames.WeComRuleFromAsync() == input.WeComRuleFrom) return new ListResultDto<SkippedPeriodDto>(new List<SkippedPeriodDto>());

        // 重建在各自的新事务里读设置，要先把新值提交，它们才读得到
        using (var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
        {
            await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.WeComRuleAssignmentFrom, input.WeComRuleFrom?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            await uow.CompleteAsync();
        }
        return await RegenerateAllAsync();
    }

    public virtual async Task<ListResultDto<RuleGroupMappingDto>> GetListAsync()
    {
        var rows = (await _repository.GetListAsync(cancellationToken: default))
            .OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.EffectiveFrom).ToList();
        var names = await GroupNamesAsync(rows.Select(r => r.AttendanceGroupId));
        return new ListResultDto<RuleGroupMappingDto>(rows.Select(r => ToDto(r, names)).ToList());
    }

    [Authorize(AttendancePermissions.RuleMappings.Create)]
    public virtual async Task<RuleGroupMappingDto> CreateAsync(CreateRuleGroupMappingDto input)
    {
        await EnsureGroupUsableAsync(null, input);
        var mapping = await _manager.CreateAsync(input.Name, input.AttendanceGroupId, input.EffectiveFrom, input.EffectiveTo);
        // 重新生成分配时要从库里读到这条登记
        await _repository.InsertAsync(mapping, autoSave: true);

        var dto = ToDto(mapping, await GroupNamesAsync(new[] { mapping.AttendanceGroupId }));
        dto.RecalculationSkipped = await RegenerateAsync(mapping.NameKey, null, RuleMappingState.Of(mapping));
        return dto;
    }

    [Authorize(AttendancePermissions.RuleMappings.Update)]
    public virtual async Task<RuleGroupMappingDto> UpdateAsync(Guid id, UpdateRuleGroupMappingDto input)
    {
        var mapping = await _repository.GetAsync(id);
        var before = RuleMappingState.Of(mapping);
        await EnsureGroupUsableAsync(before, input);
        await _manager.UpdateAsync(mapping, input.AttendanceGroupId, input.EffectiveFrom, input.EffectiveTo);
        await _repository.UpdateAsync(mapping, autoSave: true);

        var dto = ToDto(mapping, await GroupNamesAsync(new[] { mapping.AttendanceGroupId }));
        dto.RecalculationSkipped = await RegenerateAsync(mapping.NameKey, before, RuleMappingState.Of(mapping));
        return dto;
    }

    [Authorize(AttendancePermissions.RuleMappings.Delete)]
    public virtual async Task<ListResultDto<SkippedPeriodDto>> DeleteAsync(Guid id)
    {
        var mapping = await _repository.GetAsync(id);
        await _manager.DeleteAsync(mapping);
        await CurrentUnitOfWork!.SaveChangesAsync();
        return new ListResultDto<SkippedPeriodDto>(await RegenerateAsync(mapping.NameKey, RuleMappingState.Of(mapping), null));
    }

    public virtual async Task<ListResultDto<UnregisteredRuleNameDto>> GetUnregisteredAsync(DateOnly from, DateOnly to)
    {
        if (await LastClosedDayAsync() is { } lastClosed && lastClosed >= from) from = lastClosed.AddDays(1);
        if (to < from) return new ListResultDto<UnregisteredRuleNameDto>(new List<UnregisteredRuleNameDto>());

        var rows = RuleSpanCoverage.Unregistered(await _spans.GetListStartingByAsync(to), await _ruleNames.LoadAsync(), from, to);
        return new ListResultDto<UnregisteredRuleNameDto>(rows
            .Select(r => new UnregisteredRuleNameDto { RuleName = r.RuleName, Key = r.Key, EmployeeCount = r.EmployeeCount, FirstDate = r.FirstDate })
            .ToList());
    }

    [Authorize(AttendancePermissions.RuleMappings.Update)]
    public virtual async Task<ListResultDto<SkippedPeriodDto>> RegenerateAllAsync()
    {
        var none = new ListResultDto<SkippedPeriodDto>(new List<SkippedPeriodDto>());
        // 全员的规则段只为算名单与观测日，在独立 UOW 里读完就放掉，不留在后面入队重算的变更跟踪器里
        List<(Guid EmployeeId, DateOnly FirstDay, DateOnly LastObserved)> employees;
        using (var read = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
        {
            employees = (await _spans.GetListStartingByAsync(DateOnly.MaxValue))
                .GroupBy(s => s.EmployeeId)
                .Select(g => (g.Key, g.Min(s => s.DateFrom), g.Max(s => s.DateTo)))
                .ToList();
            await read.CompleteAsync();
        }
        if (employees.Count == 0) return none;

        var range = RuleMappingImpact.RebuildRange(employees.Min(e => e.FirstDay), await LastClosedDayAsync());
        var lastObserved = employees.ToDictionary(e => e.EmployeeId, e => e.LastObserved);
        // 几百人一次重建：分批各开一个事务，避免一个变更跟踪器常驻全部分配
        var changed = new HashSet<Guid>();
        try
        {
            foreach (var batch in employees.Select(e => e.EmployeeId).Chunk(AttendanceConsts.ScheduleRegenerationBatchSize))
            {
                using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
                changed.UnionWith(await _writer.RegenerateAsync(batch, range.From));
                await uow.CompleteAsync();
            }
        }
        catch when (changed.Count > 0)
        {
            // 已提交的批次分配变了，重试时它们看起来没变化、不会再入队；外层 UOW 随异常回滚，所以在独立事务里先把它们的重算排上
            using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
            await QueueRecalculationAsync(range, changed, lastObserved);
            await uow.CompleteAsync();
            throw;
        }
        if (changed.Count == 0) return none;

        // 外层 UOW 靠 READ COMMITTED 看到各批已提交的分配；重算一次整体入队：分批各自入队会撞上前一批刚建的同周期 Run 而被跳过
        return new ListResultDto<SkippedPeriodDto>(await QueueRecalculationAsync(range, changed, lastObserved));
    }

    /// <summary>有变化的人从重建起点重算到他们中最晚的观测日。</summary>
    private async Task<List<SkippedPeriodDto>> QueueRecalculationAsync((DateOnly From, DateOnly To) range, IReadOnlyCollection<Guid> changed,
        IReadOnlyDictionary<Guid, DateOnly> lastObserved)
    {
        if (RuleMappingImpact.RecalculationRange(range, changed.Max(id => lastObserved[id])) is not { } recalc) return new List<SkippedPeriodDto>();
        var ids = changed.ToList();
        var days = recalc.To.DayNumber - recalc.From.DayNumber + 1;
        return await _planner.RecalculateAsync(new CalculationImpact(days * ids.Count, ids.Count, recalc.From, recalc.To, ids));
    }

    /// <summary>规则段去括号后与这条登记同键、且在受影响日子里有观测的员工，重新生成企微规则分配，再重算有变化的人。</summary>
    private async Task<List<SkippedPeriodDto>> RegenerateAsync(string key, RuleMappingState? before, RuleMappingState? after)
    {
        if (RuleMappingImpact.RegenerationRange(before, after, await LastClosedDayAsync()) is not { } range) return new List<SkippedPeriodDto>();

        // 规则名只有几十个：先挑出同键的名字，只读用过这些名字的人的段，不必把全员的段读进来
        var names = (await _spans.GetRuleNamesAsync())
            .Where(n => string.Equals(RuleNameKey.Normalize(n), key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (names.Count == 0) return new List<SkippedPeriodDto>();
        var spans = await _spans.GetListByEmployeesStartingByAsync(await _spans.GetEmployeeIdsByRuleNamesAsync(names, range.To), range.To);
        var candidates = spans.GroupBy(s => s.EmployeeId)
            .Where(g => RuleSpanCoverage.UpToNextSpan(g).Any(c => c.Overlaps(range.From, range.To) && string.Equals(RuleNameKey.Normalize(c.RuleName), key, StringComparison.OrdinalIgnoreCase)))
            .Select(g => g.Key)
            .ToList();
        var changed = await _writer.RegenerateAsync(candidates, range.From);
        if (changed.Count == 0) return new List<SkippedPeriodDto>();

        var lastObserved = spans.Where(s => changed.Contains(s.EmployeeId)).Max(s => s.DateTo);
        if (RuleMappingImpact.RecalculationRange(range, lastObserved) is not { } recalc) return new List<SkippedPeriodDto>();

        var days = recalc.To.DayNumber - recalc.From.DayNumber + 1;
        return await _planner.RecalculateAsync(new CalculationImpact(days * changed.Count, changed.Count, recalc.From, recalc.To, changed));
    }

    private async Task<DateOnly?> LastClosedDayAsync()
    {
        var closed = await _closed.GetClosedRangesAsync(DateOnly.MinValue, DateOnly.MaxValue);
        return closed.Count > 0 ? closed.Max(r => r.To) : null;
    }

    /// <summary>停用组排不出班，新登记或改指到停用组一律拒绝；停用前已登记的仍可缩短，但不能再延长。</summary>
    private async Task EnsureGroupUsableAsync(RuleMappingState? before, UpdateRuleGroupMappingDto input)
    {
        if (input.AttendanceGroupId is not { } groupId) return;
        var group = await _groups.GetAsync(groupId, includeDetails: false);
        if (group.IsActive) return;
        var shrinking = before is { } old && old.AttendanceGroupId == groupId
            && input.EffectiveFrom >= old.EffectiveFrom && (input.EffectiveTo ?? DateOnly.MaxValue) <= old.To;
        if (!shrinking)
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupInactive).WithData("AttendanceGroupId", groupId);
    }

    private async Task<Dictionary<Guid, string>> GroupNamesAsync(IEnumerable<Guid?> groupIds)
    {
        var ids = groupIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, string>();
        return (await _groups.GetListByIdsAsync(ids)).ToDictionary(g => g.Id, g => g.Name);
    }

    private RuleGroupMappingDto ToDto(RuleGroupMapping mapping, IReadOnlyDictionary<Guid, string> groupNames)
    {
        var dto = ObjectMapper.Map<RuleGroupMapping, RuleGroupMappingDto>(mapping);
        dto.AttendanceGroupName = mapping.AttendanceGroupId is { } id ? groupNames.GetValueOrDefault(id) : null;
        return dto;
    }
}
