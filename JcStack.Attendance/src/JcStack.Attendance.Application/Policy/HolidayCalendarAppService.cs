using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.EventBus.Local;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Policy;

[Authorize(AttendancePermissions.HolidayCalendars.Default)]
public class HolidayCalendarAppService : AttendanceAppService, IHolidayCalendarAppService
{
    private readonly IHolidayCalendarRepository _repository;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly HolidayCalendarManager _manager;
    private readonly ILocalEventBus _localEventBus;
    private readonly ConfigChangeRecalculationPlanner _planner;

    public HolidayCalendarAppService(IHolidayCalendarRepository repository, IAttendanceGroupRepository groupRepository, HolidayCalendarManager manager,
        ILocalEventBus localEventBus, ConfigChangeRecalculationPlanner planner)
    {
        _repository = repository;
        _groupRepository = groupRepository;
        _manager = manager;
        _localEventBus = localEventBus;
        _planner = planner;
    }

    public virtual async Task<HolidayCalendarDto> GetAsync(Guid id)
    {
        var calendar = await _repository.GetAsync(id);
        var dto = ObjectMapper.Map<HolidayCalendar, HolidayCalendarDto>(calendar);
        dto.StatutoryNotAdopted = await IsStatutoryNotAdoptedAsync(calendar, new Dictionary<int, StatutoryHolidayYear?>());
        return dto;
    }

    public virtual async Task<PagedResultDto<HolidayCalendarDto>> GetListAsync(GetHolidayCalendarListInput input)
    {
        var count = await _repository.GetCountAsync(input.Filter, input.Year, input.Code);
        var items = await _repository.GetPagedListAsync(input.Filter, input.Year, input.Code, input.SkipCount, input.MaxResultCount, input.Sorting);
        var dtos = ObjectMapper.Map<List<HolidayCalendar>, List<HolidayCalendarDto>>(items);
        // 缓存按年查一次：一页里的日历通常只跨一两个年份
        var publishedByYear = new Dictionary<int, StatutoryHolidayYear?>();
        for (var i = 0; i < items.Count; i++)
            dtos[i].StatutoryNotAdopted = await IsStatutoryNotAdoptedAsync(items[i], publishedByYear);
        return new PagedResultDto<HolidayCalendarDto>(count, dtos);
    }

    /// <summary>自动填充不动已改过的默认日历，所以国家安排里有这本日历既没有条目、也没有排除记录的日期时要在读取时提醒——
    /// 这正是预填会补进来的日子。只是类型不同的日子不算：预填不改已有条目，提醒了 HR 也消不掉。
    /// **只读缓存**：列表与详情是高频读取，不能因为打开页面就对外拉数据。</summary>
    private async Task<bool> IsStatutoryNotAdoptedAsync(HolidayCalendar calendar, Dictionary<int, StatutoryHolidayYear?> publishedByYear)
    {
        if (!calendar.IsDefault)
            return false;

        if (!publishedByYear.TryGetValue(calendar.Year, out var published))
            publishedByYear[calendar.Year] = published = await FindPublishedAsync(calendar.Year);
        if (published == null)
            return false;

        var covered = calendar.Entries.Select(e => e.Date).Concat(calendar.Exclusions.Select(e => e.Date)).ToHashSet();
        return published.Entries.Any(e => !covered.Contains(e.Date));
    }

    /// <summary>与自动填充有一处不同：租户法域留空时这里按 zh-CN 比较，自动填充则不拦任何法域。</summary>
    private async Task<StatutoryHolidayYear?> FindPublishedAsync(int year)
    {
        var cached = await FindCachedStatutoryYearAsync(year);
        return cached is { Published: true } && StatutoryRegion.Matches(await GetHolidayRegionAsync(), cached.Region) ? cached : null;
    }

    [Authorize(AttendancePermissions.HolidayCalendars.Create)]
    public virtual async Task<HolidayCalendarDto> CreateAsync(CreateUpdateHolidayCalendarDto input)
    {
        var calendar = new HolidayCalendar(GuidGenerator.Create(), CurrentTenant.Id, input.Code, input.Year, input.Name, input.IsActive);
        await _manager.EnsureUniqueAsync(calendar);
        await _repository.InsertAsync(calendar);

        // 考勤组按 code 引用日历：新建的日历一旦启用且已有活跃考勤组引用同一 code，会立刻改变那一年的排班
        if (calendar.IsActive && await IsReferencedByActiveGroupAsync(calendar.Code))
            await _localEventBus.PublishAsync(new ScheduleInvalidatedEto(calendar.Year));

        return ObjectMapper.Map<HolidayCalendar, HolidayCalendarDto>(calendar);
    }

    [Authorize(AttendancePermissions.HolidayCalendars.Update)]
    public virtual async Task<HolidayCalendarDto> UpdateAsync(Guid id, CreateUpdateHolidayCalendarDto input)
    {
        var calendar = await _repository.GetAsync(id);
        if (input.Year != calendar.Year)
            throw new BusinessException(AttendanceErrorCodes.HolidayEntryDateOutOfYear).WithData("Year", input.Year);

        var previousCode = calendar.Code;
        var previousActive = calendar.IsActive;
        var previousDefault = calendar.IsDefault;

        if (previousActive && (!input.IsActive || input.Code != previousCode))
            await EnsureNotReferencedByActiveGroupAsync(previousCode);
        if (previousActive && !input.IsActive)
            await EnsureNotDefaultFallbackAsync(calendar);

        calendar.SetCode(input.Code);
        calendar.SetName(input.Name);
        calendar.SetActive(input.IsActive);

        await _manager.EnsureUniqueAsync(calendar);
        await _repository.UpdateAsync(calendar);

        // 启用状态翻转或 code 改了都可能让某个考勤组年度看到的假期口径变了；没显式指定日历的考勤组按默认日历兜底（见 ScheduleGenerator），
        // 所以默认日历本身也要纳入判断，不能只看变化前后的 code 是否被引用
        var toggledOrRenamed = previousActive != calendar.IsActive || previousCode != calendar.Code;
        if (toggledOrRenamed)
        {
            var activeGroups = await _groupRepository.GetActiveListAsync();
            if (previousDefault || IsReferencedByActiveGroup(activeGroups, previousCode) || IsReferencedByActiveGroup(activeGroups, calendar.Code))
                await _localEventBus.PublishAsync(new ScheduleInvalidatedEto(calendar.Year));
        }

        return ObjectMapper.Map<HolidayCalendar, HolidayCalendarDto>(calendar);
    }

    [Authorize(AttendancePermissions.HolidayCalendars.Delete)]
    public virtual async Task DeleteAsync(Guid id)
    {
        var calendar = await _repository.GetAsync(id);
        if (calendar.IsActive)
        {
            await EnsureNotReferencedByActiveGroupAsync(calendar.Code);
            await EnsureNotDefaultFallbackAsync(calendar);
        }

        var affectsSchedules = calendar.IsDefault;

        await _repository.DeleteAsync(id);

        // 被引用或者是默认日历的日历一删，落在它年度里的排班全都要跟着重排
        if (affectsSchedules)
            await _localEventBus.PublishAsync(new ScheduleInvalidatedEto(calendar.Year));
    }

    /// <summary>考勤组按 code（而非日历 Id）引用日历，判定「这本日历是否牵动排班」要看是否有活跃考勤组引用同一 code。</summary>
    private async Task<bool> IsReferencedByActiveGroupAsync(string code)
        => IsReferencedByActiveGroup(await _groupRepository.GetActiveListAsync(), code);

    /// <summary>删除、停用或改码前确认没有启用中的考勤组还引用这个 code；任一版本引用都算，旧版本覆盖的日子重排时同样要读它。</summary>
    private async Task EnsureNotReferencedByActiveGroupAsync(string code)
    {
        // 考勤组按 code 引用日历，缺失的 code 在生成排班时不会报错，只会把整年的节假日和调休悄悄当成普通日——所以宁可拒绝
        var count = (await _groupRepository.GetActiveListAsync()).Count(g => g.ReferencedCalendarCodes.Contains(code));
        if (count > 0)
            throw new BusinessException(AttendanceErrorCodes.HolidayCalendarInUse).WithData("Code", code).WithData("Count", count);
    }

    /// <summary>没选日历的启用组按当年启用中的默认日历排节假日；这本一旦停用或删除，那一年的节假日会悄悄变成普通工作日。
    /// 只在停用或删除时拦：改编码不影响兜底，兜底按默认标记找日历而不按编码。</summary>
    private async Task EnsureNotDefaultFallbackAsync(HolidayCalendar calendar)
    {
        if (!calendar.IsActive || !calendar.IsDefault)
            return;
        var count = (await _groupRepository.GetActiveListAsync()).Count(g => g.Timeline().Any(v => v.Rules.HolidayCalendarCode == null));
        if (count > 0)
            throw new BusinessException(AttendanceErrorCodes.HolidayCalendarDefaultInUse).WithData("Year", calendar.Year).WithData("Count", count);
    }

    private static bool IsReferencedByActiveGroup(IReadOnlyList<AttendanceGroup> groups, string code)
        => groups.Any(g => g.ReferencedCalendarCodes.Contains(code));

    [Authorize(AttendancePermissions.HolidayCalendars.Update)]
    public virtual async Task<HolidayCalendarDto> ReplaceEntriesAsync(Guid id, ReplaceHolidayEntriesDto input)
    {
        var calendar = await _repository.GetAsync(id);
        var entries = ToEntries(input);
        // 必须在改动落到实体上之前比较，否则比出来永远没有差异
        var changed = calendar.ChangedDates(entries);
        calendar.ReplaceEntries(entries, input.Exclusions);
        // 重算 Run 在本请求里先同步重排区间，新条目得先落库，生成器才读得到
        await _repository.UpdateAsync(calendar, autoSave: true);

        var dto = ObjectMapper.Map<HolidayCalendar, HolidayCalendarDto>(calendar);
        if (input.RecalculateAfterSave && changed.Count > 0)
            dto.RecalculationSkipped = await _planner.RecalculateAsync(await _planner.ImpactOfCalendarAsync(calendar, changed));
        return dto;
    }

    [Authorize(AttendancePermissions.HolidayCalendars.Update)]
    public virtual async Task<ConfigChangeImpactDto> GetReplaceEntriesImpactAsync(Guid id, ReplaceHolidayEntriesDto input)
    {
        var calendar = await _repository.GetAsync(id);
        var changed = calendar.ChangedDates(ToEntries(input));
        if (changed.Count == 0) return new ConfigChangeImpactDto();

        var impact = await _planner.ImpactOfCalendarAsync(calendar, changed);
        return new ConfigChangeImpactDto
        {
            ChangedFields = ["HolidayEntries"],
            Days = impact.Days,
            Employees = impact.Employees,
            From = impact.From,
            To = impact.To
        };
    }

    private static List<(DateOnly Date, HolidayEntryType Type, string? Description, HolidayEntrySource Source)> ToEntries(ReplaceHolidayEntriesDto input)
        => input.Entries.Select(x => (x.Date, x.Type, x.Description, x.Source)).ToList();

    [Authorize(AttendancePermissions.HolidayCalendars.Update)]
    public virtual async Task<HolidayCalendarDto> SetDefaultAsync(Guid id)
    {
        var calendar = await _repository.GetAsync(id);
        await _manager.SetDefaultAsync(calendar);
        await _repository.UpdateAsync(calendar);
        return ObjectMapper.Map<HolidayCalendar, HolidayCalendarDto>(calendar);
    }
}
