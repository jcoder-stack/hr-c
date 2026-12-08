using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Policy;

[Authorize(AttendancePermissions.Shifts.Default)]
public class ShiftAppService : AttendanceAppService, IShiftAppService
{
    private readonly IShiftRepository _repository;
    private readonly ShiftManager _manager;
    private readonly ConfigChangeRecalculationPlanner _planner;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly IScheduleOverrideRepository _overrideRepository;
    private readonly IEmployeeDayScheduleRepository _scheduleRepository;
    private readonly IAttendancePeriodRepository _periodRepository;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly PolicyVersionManager _versionManager;

    public ShiftAppService(IShiftRepository repository, ShiftManager manager, ConfigChangeRecalculationPlanner planner, IAttendanceGroupRepository groupRepository,
        IScheduleOverrideRepository overrideRepository, IEmployeeDayScheduleRepository scheduleRepository, IAttendancePeriodRepository periodRepository, ITenantTimeZoneProvider tenantTimeZone,
        PolicyVersionManager versionManager)
    {
        _repository = repository;
        _manager = manager;
        _planner = planner;
        _groupRepository = groupRepository;
        _overrideRepository = overrideRepository;
        _scheduleRepository = scheduleRepository;
        _periodRepository = periodRepository;
        _tenantTimeZone = tenantTimeZone;
        _versionManager = versionManager;
    }

    /// <summary>详情与列表显示今天在用的那一版：班次上存的是最新一版，可能还没生效。</summary>
    public virtual async Task<ShiftDto> GetAsync(Guid id)
    {
        var shift = await _repository.GetAsync(id);
        var today = await GetTodayAsync();
        var inUse = await GetShiftsInUseAsync(today);
        return WithInUse(ToDto(shift, shift.AsOf(today)), inUse);
    }

    public virtual async Task<PagedResultDto<ShiftDto>> GetListAsync(GetShiftListInput input)
    {
        var today = await GetTodayAsync();
        var inUse = await GetShiftsInUseAsync(today);
        if (string.IsNullOrWhiteSpace(input.Filter))
        {
            var count = await _repository.GetCountAsync(null);
            var items = await _repository.GetPagedListAsync(null, input.SkipCount, input.MaxResultCount, input.Sorting, includeDetails: true);
            return new PagedResultDto<ShiftDto>(count, items.Select(x => WithInUse(ToDto(x, x.AsOf(today)), inUse)).ToList());
        }

        // 名称随版本变，库里的列是最新一版的；按今天在用的名称搜只能取回来筛，班次只有几十个
        var filter = input.Filter.Trim();
        var matched = (await _repository.GetPagedListAsync(null, 0, int.MaxValue, input.Sorting, includeDetails: true))
            .Select(x => (Shift: x, Today: x.AsOf(today)))
            .Where(x => x.Shift.Code.Contains(filter, StringComparison.OrdinalIgnoreCase) || x.Today.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new PagedResultDto<ShiftDto>(matched.Count,
            matched.Skip(input.SkipCount).Take(input.MaxResultCount).Select(x => WithInUse(ToDto(x.Shift, x.Today), inUse)).ToList());
    }

    private async Task<HashSet<Guid>> GetShiftsInUseAsync(DateOnly today)
        => (await _groupRepository.GetActiveListAsync()).SelectMany(g => g.ShiftIdsInUseFrom(today)).ToHashSet();

    private static ShiftDto WithInUse(ShiftDto dto, HashSet<Guid> inUse)
    {
        dto.InUse = inUse.Contains(dto.Id);
        return dto;
    }

    public virtual async Task<ShiftDto> GetVersionAsync(Guid id, DateOnly? date)
    {
        var shift = await _repository.GetAsync(id);
        PolicyVersionManager.EnsureVersionDateGiven(shift.Timeline().Select(e => e.From).ToList(), date);
        return ToDto(shift, VersionOf(shift, date));
    }

    [Authorize(AttendancePermissions.Shifts.Update)]
    public virtual async Task<ListResultDto<SkippedPeriodDto>> DeleteVersionAsync(Guid id, DateOnly? effectiveFrom, bool undatedVersion = false)
    {
        var shift = await _repository.GetAsync(id);
        var (from, to) = await _versionManager.DeleteShiftVersionAsync(shift, effectiveFrom, undatedVersion);
        await _repository.UpdateAsync(shift);
        return new ListResultDto<SkippedPeriodDto>(await _planner.RecalculateAsync(await _planner.ImpactOfAsync(attendanceGroupId: null, shiftId: id, from, to)));
    }

    [Authorize(AttendancePermissions.Shifts.Create)]
    public virtual async Task<ShiftDto> CreateAsync(CreateUpdateShiftDto input)
    {
        var shift = BuildShift(GuidGenerator.Create(), CurrentTenant.Id, input);
        shift.SetOvertimeStartTime(input.OvertimeStartTime);
        if (input.ColorIndex is { } color) shift.SetColor(color);
        else await _manager.AssignColorAsync(shift);
        await ValidateRestPeriodAsync(shift);
        await _manager.EnsureCodeUniqueAsync(shift);
        await _repository.InsertAsync(shift);
        return ToDto(shift);
    }

    [Authorize(AttendancePermissions.Shifts.Update)]
    public virtual async Task<ShiftDto> UpdateAsync(Guid id, CreateUpdateShiftDto input)
    {
        var shift = await _repository.GetAsync(id);
        PolicyVersionManager.EnsureVersionDateGiven(shift.Timeline().Select(e => e.From).ToList(), input.EffectiveFrom, input.UndatedVersion);
        // 与那天在用的一版比较：修正一版比的是它自己，新增一版比的是它接替的那一版
        var changedBeforeSave = CalculationAffectingFields.For(VersionOf(shift, input.EffectiveFrom), input);
        // 类型决定了实体的字段集，改类型等于换一个班次；沿用旧班次会让历史排班的口径悄悄改变
        if (shift.Type != input.Type)
            throw new BusinessException(AttendanceErrorCodes.ShiftTypeImmutable).WithData("Type", input.Type);
        var rules = ToRules(input);
        await _manager.EnsureOvertimeStartTimeKeptAsync(shift, rules.OvertimeStartTime);

        shift.SetCode(input.Code);
        if (input.ColorIndex is { } color) shift.SetColor(color);
        var (from, to) = await _versionManager.SaveShiftRulesAsync(shift, input.EffectiveFrom, rules,
            await SettingProvider.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes), input.UndatedVersion);
        await _manager.EnsureCodeUniqueAsync(shift);
        await _repository.UpdateAsync(shift);

        var dto = ToDto(shift, VersionOf(shift, input.EffectiveFrom));
        if (input.RecalculateAfterSave && changedBeforeSave.Count > 0)
            dto.RecalculationSkipped = await _planner.RecalculateAsync(await _planner.ImpactOfAsync(attendanceGroupId: null, shiftId: id, from, to));
        return dto;
    }

    [Authorize(AttendancePermissions.Shifts.Delete)]
    public virtual async Task DeleteAsync(Guid id)
    {
        await EnsureNotReferencedAsync(id);
        await _repository.DeleteAsync(id);
    }

    /// <summary>删除前确认没有考勤组、单日例外或排班行还指着这个班次，否则之后排班或重算会报「班次不存在」。
    /// 考勤组含已停用的：重新启用后模式原样生效。排班行与单日例外只放过已封账周期里今天以前的日期——那些日子不会再重排重算。</summary>
    private async Task EnsureNotReferencedAsync(Guid shiftId)
    {
        var today = await GetTodayAsync();
        var yesterday = today.AddDays(-1);
        var closedHistory = (await _periodRepository.GetClosedRangesAsync(DateOnly.MinValue, yesterday))
            .Select(r => r with { To = r.To < yesterday ? r.To : yesterday }).ToList();

        var groups = (await _groupRepository.GetListReferencingShiftAsync(shiftId)).Count;
        var overrides = await _overrideRepository.CountByShiftAsync(shiftId, closedHistory);
        var schedules = await _scheduleRepository.CountByShiftAsync(shiftId, closedHistory);
        if (groups + overrides + schedules > 0)
            throw new BusinessException(AttendanceErrorCodes.ShiftInUse)
                .WithData("GroupCount", groups).WithData("OverrideCount", overrides).WithData("ScheduleCount", schedules);
    }

    [Authorize(AttendancePermissions.Shifts.Update)]
    public virtual async Task<ConfigChangeImpactDto> GetUpdateImpactAsync(Guid id, CreateUpdateShiftDto input)
    {
        var shift = await _repository.GetAsync(id);
        PolicyVersionManager.EnsureVersionDateGiven(shift.Timeline().Select(e => e.From).ToList(), input.EffectiveFrom, input.UndatedVersion);
        var changed = CalculationAffectingFields.For(VersionOf(shift, input.EffectiveFrom), input);
        if (changed.Count == 0) return new ConfigChangeImpactDto();

        var (from, to) = _versionManager.RangeOfSave(shift, input.EffectiveFrom, input.UndatedVersion);
        var impact = await _planner.ImpactOfAsync(attendanceGroupId: null, shiftId: id, from, to);
        return new ConfigChangeImpactDto
        {
            ChangedFields = changed.ToList(),
            Days = impact.Days,
            Employees = impact.Employees,
            From = impact.From,
            To = impact.To
        };
    }

    /// <summary>生效日为空即唯一且没有生效日的那一版（调用前已校验）。</summary>
    private static Shift VersionOf(Shift shift, DateOnly? effectiveFrom)
        => shift.AsOf(effectiveFrom ?? DateOnly.MinValue);

    /// <summary>规则取 <paramref name="version"/>（默认班次上最新一版），审计字段与版本列表取班次本身：旧版本的视图不带审计信息。</summary>
    private ShiftDto ToDto(Shift shift, Shift? version = null)
    {
        var dto = ObjectMapper.Map<Shift, ShiftDto>(version ?? shift);
        dto.CreationTime = shift.CreationTime; dto.CreatorId = shift.CreatorId;
        dto.LastModificationTime = shift.LastModificationTime; dto.LastModifierId = shift.LastModifierId;
        dto.Versions = shift.Timeline().Select(e => new PolicyVersionDto { EffectiveFrom = e.From, Name = e.Rules.Name }).ToList();
        return dto;
    }

    private async Task<DateOnly> GetTodayAsync() => LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());

    /// <summary>把输入组装成一版规则；字段集与类型不符的输入在这里拒绝，班段、弹性、窗口的取值校验在版本时间线里按创建班次的口径做。</summary>
    private static ShiftRules ToRules(CreateUpdateShiftDto input)
    {
        switch (input.Type)
        {
            case ShiftType.Free:
                RequireFree(input);
                return new ShiftRules(input.Name, ShiftType.Free, Array.Empty<CheckInSegment>(), 0, 0, null, null, null, null, null, null,
                    input.OvertimeStartTime, input.PunchWindowStart, input.PunchWindowEnd) { RestBreaks = ToRestBreaks(input.RestBreaks) };
            case ShiftType.Fixed:
                return new ShiftRules(input.Name, ShiftType.Fixed, ToSegments(input.Segments), input.LateToleranceMinutes, input.EarlyLeaveToleranceMinutes,
                    null, null, null, null, input.LunchStart, input.LunchEnd, input.OvertimeStartTime, input.PunchWindowStart, input.PunchWindowEnd) { RestBreaks = ToRestBreaks(input.RestBreaks) };
            default:
                var (punchCount, flexInStart, flexInEnd, workMinutes) = RequireFlexible(input);
                return new ShiftRules(input.Name, input.Type, Array.Empty<CheckInSegment>(), input.LateToleranceMinutes, input.EarlyLeaveToleranceMinutes,
                    punchCount, flexInStart, flexInEnd, workMinutes, input.LunchStart, input.LunchEnd, input.OvertimeStartTime, input.PunchWindowStart, input.PunchWindowEnd) { RestBreaks = ToRestBreaks(input.RestBreaks) };
        }
    }

    // 阈值是租户设置，领域层不读设置，取好再传进去
    private async Task ValidateRestPeriodAsync(Shift shift)
        => shift.ValidateRestPeriod(await SettingProvider.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes));

    private static Shift BuildShift(Guid id, Guid? tenantId, CreateUpdateShiftDto input)
    {
        if (input.Type != ShiftType.Fixed && input.RestBreaks.Count > 0)
            throw new BusinessException(AttendanceErrorCodes.ShiftRestPeriodInvalid).WithData("Reason", "BreakNotFixed");
        if (input.Type == ShiftType.Free)
        {
            RequireFree(input);
            return Shift.CreateFree(id, tenantId, input.Code, input.Name, input.PunchWindowStart, input.PunchWindowEnd);
        }
        if (input.Type == ShiftType.Fixed)
            return Shift.CreateFixed(id, tenantId, input.Code, input.Name, ToSegments(input.Segments), input.LateToleranceMinutes, input.EarlyLeaveToleranceMinutes,
                input.LunchStart, input.LunchEnd, input.PunchWindowStart, input.PunchWindowEnd, ToRestBreaks(input.RestBreaks));
        var (punchCount, flexInStart, flexInEnd, workMinutes) = RequireFlexible(input);
        return Shift.CreateFlexible(id, tenantId, input.Code, input.Name, punchCount, flexInStart, flexInEnd, workMinutes, input.LunchStart, input.LunchEnd, input.LateToleranceMinutes, input.EarlyLeaveToleranceMinutes,
            input.PunchWindowStart, input.PunchWindowEnd);
    }

    private static (int PunchCount, TimeSpan FlexInStart, TimeSpan FlexInEnd, int WorkMinutes) RequireFlexible(CreateUpdateShiftDto input)
    {
        if (!input.RequiredPunchCount.HasValue || !input.FlexInStart.HasValue || !input.FlexInEnd.HasValue || !input.WorkDurationMinutes.HasValue)
            throw new BusinessException(AttendanceErrorCodes.ShiftFlexibleConfigInvalid).WithData("Reason", "MissingFields");
        return (input.RequiredPunchCount.Value, input.FlexInStart.Value, input.FlexInEnd.Value, input.WorkDurationMinutes.Value);
    }

    private static void RequireFree(CreateUpdateShiftDto input)
    {
        if (input.Segments.Count > 0 || input.RequiredPunchCount.HasValue || input.FlexInStart.HasValue || input.FlexInEnd.HasValue || input.WorkDurationMinutes.HasValue || input.LunchStart.HasValue || input.LunchEnd.HasValue)
            throw new BusinessException(AttendanceErrorCodes.ShiftFreeConfigInvalid).WithData("Reason", "SegmentsOrFlexibleFields");
    }

    private static IReadOnlyList<ShiftRestBreak> ToRestBreaks(List<ShiftRestBreakDto> breaks)
        => breaks.Select(x => new ShiftRestBreak(x.Start, x.End)).ToList();

    private static IReadOnlyList<CheckInSegment> ToSegments(List<CheckInSegmentDto> segments)
        => segments.Select(x => new CheckInSegment(x.Index, x.Start, x.End)).ToList();
}
