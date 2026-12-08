using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Authorize(AttendancePermissions.AttendanceGroups.Default)]
public class AttendanceGroupAppService : AttendanceAppService, IAttendanceGroupAppService
{
    private readonly IAttendanceGroupRepository _repository;
    private readonly IEmployeeAssignmentRepository _assignmentRepository;
    private readonly IAssignmentRuleRepository _ruleRepository;
    private readonly IRuleGroupMappingRepository _mappingRepository;
    private readonly AttendanceGroupManager _manager;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ConfigChangeRecalculationPlanner _planner;
    private readonly IScheduleOverrideRepository _overrideRepository;
    private readonly IEmployeeDayScheduleRepository _scheduleRepository;
    private readonly IAttendancePeriodRepository _periodRepository;
    private readonly PolicyVersionManager _versionManager;

    public AttendanceGroupAppService(IAttendanceGroupRepository repository, IEmployeeAssignmentRepository assignmentRepository, IAssignmentRuleRepository ruleRepository, AttendanceGroupManager manager,
        ITenantTimeZoneProvider tenantTimeZone, ConfigChangeRecalculationPlanner planner, IScheduleOverrideRepository overrideRepository, IEmployeeDayScheduleRepository scheduleRepository,
        IAttendancePeriodRepository periodRepository, PolicyVersionManager versionManager, IRuleGroupMappingRepository mappingRepository)
    {
        _repository = repository;
        _assignmentRepository = assignmentRepository;
        _ruleRepository = ruleRepository;
        _manager = manager;
        _tenantTimeZone = tenantTimeZone;
        _planner = planner;
        _overrideRepository = overrideRepository;
        _scheduleRepository = scheduleRepository;
        _periodRepository = periodRepository;
        _versionManager = versionManager;
        _mappingRepository = mappingRepository;
    }

    /// <summary>详情与列表显示今天在用的那一版：组上存的是最新一版，可能还没生效。</summary>
    public virtual async Task<AttendanceGroupDto> GetAsync(Guid id)
    {
        var group = await _repository.GetAsync(id);
        return ToDto(group, group.AsOf(await GetTodayAsync()));
    }

    public virtual async Task<PagedResultDto<AttendanceGroupDto>> GetListAsync(GetAttendanceGroupListInput input)
    {
        var today = await GetTodayAsync();
        if (string.IsNullOrWhiteSpace(input.Filter))
        {
            var count = await _repository.GetCountAsync(null, input.IsActive);
            var items = await _repository.GetPagedListAsync(null, input.IsActive, input.SkipCount, input.MaxResultCount, input.Sorting);
            return new PagedResultDto<AttendanceGroupDto>(count, items.Select(g => ToDto(g, g.AsOf(today))).ToList());
        }

        // 名称随版本变，库里的列是最新一版的；按今天在用的名称搜只能取回来筛，考勤组只有几十个
        var filter = input.Filter.Trim();
        var matched = (await _repository.GetPagedListAsync(null, input.IsActive, 0, int.MaxValue, input.Sorting))
            .Select(g => (Group: g, Today: g.AsOf(today)))
            .Where(x => x.Group.Code.Contains(filter, StringComparison.OrdinalIgnoreCase) || x.Today.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new PagedResultDto<AttendanceGroupDto>(matched.Count,
            matched.Skip(input.SkipCount).Take(input.MaxResultCount).Select(x => ToDto(x.Group, x.Today)).ToList());
    }

    public virtual async Task<AttendanceGroupDto> GetVersionAsync(Guid id, DateOnly? date)
    {
        var group = await _repository.GetAsync(id);
        PolicyVersionManager.EnsureVersionDateGiven(group.Timeline().Select(e => e.From).ToList(), date);
        return ToDto(group, VersionOf(group, date));
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task<ListResultDto<SkippedPeriodDto>> DeleteVersionAsync(Guid id, DateOnly? effectiveFrom, bool undatedVersion = false)
    {
        var group = await _repository.GetAsync(id);
        var today = await GetTodayAsync();
        var typeToday = group.AsOf(today).WorkPattern.Type;
        var (from, to) = await _versionManager.DeleteGroupVersionAsync(group, effectiveFrom, undatedVersion);
        await _repository.UpdateAsync(group);
        await ClearAnchorsIfTodaysPatternTypeChangedAsync(group, today, typeToday);
        return new ListResultDto<SkippedPeriodDto>(await _planner.RecalculateAsync(await _planner.ImpactOfAsync(attendanceGroupId: id, shiftId: null, from, to)));
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Create)]
    public virtual async Task<AttendanceGroupDto> CreateAsync(CreateUpdateAttendanceGroupDto input)
    {
        var pattern = ToPattern(input.WorkPattern);
        var shiftMatch = ToShiftMatch(input.ShiftMatch);
        await _manager.EnsureShiftsExistAsync(pattern, shiftMatch);
        await _manager.EnsureHolidayCalendarExistsAsync(input.HolidayCalendarCode);

        var group = new AttendanceGroup(GuidGenerator.Create(), CurrentTenant.Id, input.Code, input.Name, pattern, ToRules(input.OvertimeRules), input.MakeupDeadlineHours, input.GenerateIssues, input.HolidayCalendarCode);
        group.SetShiftMatch(shiftMatch);
        group.SetOvertimeEnabled(input.OvertimeEnabled);
        group.SetMonthlyOvertimeCap(input.MonthlyOvertimeCapMinutes);
        group.SetAbsenceLadder(input.LateAbsenceGraceMinutes, input.LateAbsenceStepMinutes, input.EarlyLeaveAbsenceGraceMinutes, input.EarlyLeaveAbsenceStepMinutes);
        group.SetSettlementMode(input.SettlementMode ?? SettlementMode.System);

        await _manager.EnsureOvertimeReadyAsync(group);
        await _manager.EnsureCodeUniqueAsync(group);
        await _repository.InsertAsync(group);
        return ToDto(group);
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task<AttendanceGroupDto> UpdateAsync(Guid id, CreateUpdateAttendanceGroupDto input)
    {
        var group = await _repository.GetAsync(id);
        PolicyVersionManager.EnsureVersionDateGiven(group.Timeline().Select(e => e.From).ToList(), input.EffectiveFrom, input.UndatedVersion);
        // 与那天在用的一版比较：修正一版比的是它自己，新增一版比的是它接替的那一版
        var previous = VersionOf(group, input.EffectiveFrom);
        var changedBeforeSave = CalculationAffectingFields.For(previous, input);
        var today = await GetTodayAsync();
        var typeToday = group.AsOf(today).WorkPattern.Type;
        var rules = await ToValidatedRulesAsync(input, previous);

        group.SetCode(input.Code);
        var (from, to) = await _versionManager.SaveGroupRulesAsync(group, input.EffectiveFrom, rules, input.UndatedVersion);

        await _manager.EnsureCodeUniqueAsync(group);
        await _repository.UpdateAsync(group);

        await ClearAnchorsIfTodaysPatternTypeChangedAsync(group, today, typeToday);

        var dto = ToDto(group, VersionOf(group, input.EffectiveFrom));
        if (input.RecalculateAfterSave && changedBeforeSave.Count > 0)
            dto.RecalculationSkipped = await _planner.RecalculateAsync(await _planner.ImpactOfAsync(attendanceGroupId: id, shiftId: null, from, to));
        return dto;
    }

    /// <summary>把输入组装成一版规则，并在交给版本时间线之前做完需要查库的校验。</summary>
    private async Task<AttendanceGroupRules> ToValidatedRulesAsync(CreateUpdateAttendanceGroupDto input, AttendanceGroup previous)
    {
        var pattern = ToPattern(input.WorkPattern);
        var shiftMatch = ToShiftMatch(input.ShiftMatch);
        await _manager.EnsureShiftsExistAsync(pattern, shiftMatch);
        await _manager.EnsureHolidayCalendarExistsAsync(input.HolidayCalendarCode);

        var rules = new AttendanceGroupRules(input.Name, pattern, input.HolidayCalendarCode, shiftMatch, input.OvertimeEnabled, ToRules(input.OvertimeRules),
            input.MonthlyOvertimeCapMinutes, input.MakeupDeadlineHours, input.GenerateIssues,
            // 前端未跟进这个字段时提交的更新 DTO 不带 SettlementMode；整批回写若一律套 System 会把人工核算组悄悄改回自动核算
            input.SettlementMode ?? previous.SettlementMode,
            input.LateAbsenceGraceMinutes, input.LateAbsenceStepMinutes, input.EarlyLeaveAbsenceGraceMinutes, input.EarlyLeaveAbsenceStepMinutes);
        await _manager.EnsureOvertimeReadyAsync(rules);
        return rules;
    }

    /// <summary>排班模式一换，分配上遗留的基准日在新模式下含义不同甚至非法（大小周要求周一，周排根本不接受基准日），一律清空由 HR 按新模式重填。
    /// 只看今天在用的那一版：分配上的基准日只有一份，未来版本换模式时今天的版本还要用它，等那一版生效后由 HR 再处理。</summary>
    private async Task ClearAnchorsIfTodaysPatternTypeChangedAsync(AttendanceGroup group, DateOnly today, WorkPatternType typeBefore)
    {
        if (group.AsOf(today).WorkPattern.Type != typeBefore)
            await ClearStaleAnchorsAsync(group.Id);
    }

    private async Task<DateOnly> GetTodayAsync() => LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());

    private async Task ClearStaleAnchorsAsync(Guid groupId)
    {
        var assignments = await _assignmentRepository.GetListByGroupAsync(groupId);
        foreach (var assignment in assignments.Where(a => a.AnchorDate.HasValue))
        {
            assignment.SetAnchorDate(null);
            await _assignmentRepository.UpdateAsync(assignment, autoSave: false);
        }
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task<ConfigChangeImpactDto> GetUpdateImpactAsync(Guid id, CreateUpdateAttendanceGroupDto input)
    {
        var group = await _repository.GetAsync(id);
        PolicyVersionManager.EnsureVersionDateGiven(group.Timeline().Select(e => e.From).ToList(), input.EffectiveFrom, input.UndatedVersion);
        var changed = CalculationAffectingFields.For(VersionOf(group, input.EffectiveFrom), input);
        if (changed.Count == 0) return new ConfigChangeImpactDto();

        var (from, to) = _versionManager.RangeOfSave(group, input.EffectiveFrom, input.UndatedVersion);
        var impact = await _planner.ImpactOfAsync(attendanceGroupId: id, shiftId: null, from, to);
        return new ConfigChangeImpactDto
        {
            ChangedFields = changed.ToList(),
            Days = impact.Days,
            Employees = impact.Employees,
            From = impact.From,
            To = impact.To
        };
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Delete)]
    public virtual async Task DeleteAsync(Guid id)
    {
        await EnsureDeletableAsync(id);
        await _repository.DeleteAsync(id);
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task<AttendanceGroupDto> ActivateAsync(Guid id)
    {
        var group = await _repository.GetAsync(id);
        group.SetActive(true);
        await _repository.UpdateAsync(group);
        return ToDto(group, group.AsOf(await GetTodayAsync()));
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task<AttendanceGroupDto> DeactivateAsync(Guid id)
    {
        await EnsureNotReferencedAsync(id);
        var group = await _repository.GetAsync(id);
        group.SetActive(false);
        await _repository.UpdateAsync(group);
        return ToDto(group, group.AsOf(await GetTodayAsync()));
    }

    /// <summary>停用之前确认没有分配、部门规则或租户默认组设置还指着这个组。只看今天或将来仍生效的引用——
    /// 历史分配和已过期的规则早就不再驱动排班，不该把组永久锁住；部门规则会持续展开出新分配，必须一并计入，否则停用后规则还能继续给人分配这个组。
    /// 默认组不以分配或规则的形式存在，却一直在给没有分配的在职员工出排班，同样算一条引用。
    /// 规则对应表同理：今天起仍指向这个组的登记，下次导入或重建时还会给人生成企微规则分配。</summary>
    private async Task EnsureNotReferencedAsync(Guid groupId)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var assignments = (await _assignmentRepository.GetListByGroupInRangeAsync(groupId, today, DateOnly.MaxValue)).Count;
        var rules = await _ruleRepository.GetCountByGroupInRangeAsync(groupId, today, DateOnly.MaxValue);
        // 对应表只有几十条，取回来在内存里筛
        var mappings = (await _mappingRepository.GetListAsync()).Count(m => m.AttendanceGroupId == groupId && m.Overlaps(today, null));
        var live = assignments + rules + mappings + (await IsTenantDefaultGroupAsync(groupId) ? 1 : 0);
        if (live > 0)
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupInUse).WithData("Count", live);
    }

    /// <summary>删除比停用严：停用的组还在库里，历史重算照样找得到它；删掉之后，凡是还可能被重排、重算的日子都会找不到组。
    /// 所以删除除了今天起的引用，还要算上未封账周期里的——已结束的分配与规则、按组设的单日例外、排班行，只放过已封账周期里今天以前的部分。
    /// 不属于任何周期的过去日期同样可能被重算，按未封账处理。规则对应表同理：指向这个组的登记还会给人生成企微规则分配，整段落在已封账历史里的才放过。</summary>
    private async Task EnsureDeletableAsync(Guid groupId)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var yesterday = today.AddDays(-1);
        var closedHistory = (await _periodRepository.GetClosedRangesAsync(DateOnly.MinValue, yesterday))
            .Select(r => r with { To = r.To < yesterday ? r.To : yesterday }).ToList();

        var assignments = await _assignmentRepository.CountByGroupAsync(groupId, closedHistory);
        var rules = await _ruleRepository.CountByGroupAsync(groupId, closedHistory);
        var overrides = await _overrideRepository.CountByGroupAsync(groupId, closedHistory);
        var schedules = await _scheduleRepository.CountByGroupAsync(groupId, closedHistory);
        var frozen = closedHistory.MergeContiguous();
        var mappings = (await _mappingRepository.GetListAsync())
            .Count(m => m.AttendanceGroupId == groupId && frozen.Contains(m.EffectiveFrom, m.EffectiveTo ?? DateOnly.MaxValue) == null);
        var isDefault = await IsTenantDefaultGroupAsync(groupId);
        if (assignments + rules + overrides + schedules + mappings > 0 || isDefault)
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupDeleteInUse)
                .WithData("AssignmentCount", assignments).WithData("RuleCount", rules)
                .WithData("OverrideCount", overrides).WithData("ScheduleCount", schedules).WithData("MappingCount", mappings)
                .WithData("DefaultCount", isDefault ? 1 : 0);
    }

    private async Task<bool> IsTenantDefaultGroupAsync(Guid groupId)
        => Guid.TryParse(await SettingProvider.GetOrNullAsync(AttendanceSettings.DefaultAttendanceGroupId), out var defaultGroupId) && defaultGroupId == groupId;

    /// <summary>生效日为空即唯一且没有生效日的那一版（调用前已校验）。</summary>
    private static AttendanceGroup VersionOf(AttendanceGroup group, DateOnly? effectiveFrom)
        => group.AsOf(effectiveFrom ?? DateOnly.MinValue);

    /// <summary>规则取 <paramref name="version"/>（默认组上最新一版），审计字段与版本列表取组本身：旧版本的视图不带审计信息。</summary>
    private AttendanceGroupDto ToDto(AttendanceGroup group, AttendanceGroup? version = null)
    {
        var dto = ObjectMapper.Map<AttendanceGroup, AttendanceGroupDto>(version ?? group);
        dto.CreationTime = group.CreationTime; dto.CreatorId = group.CreatorId;
        dto.LastModificationTime = group.LastModificationTime; dto.LastModifierId = group.LastModifierId;
        dto.Versions = group.Timeline().Select(e => new PolicyVersionDto { EffectiveFrom = e.From, Name = e.Rules.Name }).ToList();
        return dto;
    }

    protected virtual WorkPattern ToPattern(WorkPatternDto dto)
        => dto.Type switch
        {
            WorkPatternType.Weekly => WorkPattern.Weekly(RequireShift(dto), dto.RestDays),
            WorkPatternType.AlternatingWeekly => WorkPattern.AlternatingWeekly(RequireShift(dto), dto.RestDays, dto.AltRestDays, RequireAnchor(dto)),
            WorkPatternType.Cycle => WorkPattern.Cycle(dto.Sequence.ToArray(), RequireAnchor(dto)),
            WorkPatternType.Rotation => WorkPattern.Rotation(RequireRotationShifts(dto), dto.RestDays, RequireRotationWeeks(dto), RequireAnchor(dto)),
            _ => throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Type", dto.Type)
        };

    private static Guid RequireShift(WorkPatternDto dto)
        => dto.ShiftId ?? throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "ShiftRequired");

    private static DateOnly RequireAnchor(WorkPatternDto dto)
        => dto.AnchorDate ?? throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "AnchorRequired");

    private static int RequireRotationWeeks(WorkPatternDto dto)
        => dto.RotationWeeks ?? throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "RotationWeeksRequired");

    // 轮换序列里的空项无法对应到任何班次，悄悄丢弃会让 [白, null, 晚] 变成合法的两班轮换，必须整体拒绝
    private static List<Guid> RequireRotationShifts(WorkPatternDto dto)
        => dto.Sequence.Any(x => !x.HasValue)
            ? throw new BusinessException(AttendanceErrorCodes.WorkPatternInvalid).WithData("Reason", "RotationShiftsInvalid")
            : dto.Sequence.Select(x => x!.Value).ToList();

    protected virtual ShiftMatch? ToShiftMatch(ShiftMatchDto? dto)
        => dto == null ? null : ShiftMatch.Create((dto.Candidates ?? new List<ShiftMatchCandidateDto>()).Select(c => new ShiftMatchCandidate(c.ShiftId, c.WindowStart, c.WindowEnd)));

    protected virtual IReadOnlyList<OvertimeRule> ToRules(List<OvertimeRuleDto> rules)
        => rules.Select(r => new OvertimeRule(r.Category, r.Compensation, r.Multiplier, r.RoundingMinutes, r.RoundingMode, r.DailyCapMinutes, r.MinimumMinutes, r.RoundingToleranceMinutes)).ToList();
}
