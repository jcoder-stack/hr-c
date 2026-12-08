using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Content;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.SettingManagement;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>弹性时长统计、刷卡人对应与起算规则。现算不落库，不影响日结果与月报。</summary>
[Authorize]
public class OvertimeMachineAppService : AttendanceAppService, IOvertimeMachineAppService
{
    private readonly OvertimeMachineReader _reader;
    private readonly IOvertimeMachinePersonRepository _people;
    private readonly IOvertimeMachinePunchRepository _punches;
    private readonly IOvertimeMachineRuleRepository _rules;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly ISettingManager _settingManager;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public OvertimeMachineAppService(OvertimeMachineReader reader, IOvertimeMachinePersonRepository people, IOvertimeMachinePunchRepository punches,
        IOvertimeMachineRuleRepository rules, IEmployeeRepository employees, IDepartmentRepository departments, IAttendanceGroupRepository groups, ISettingManager settingManager,
        ITenantTimeZoneProvider tenantTimeZone)
    {
        _reader = reader; _people = people; _punches = punches; _rules = rules;
        _employees = employees; _departments = departments; _groups = groups; _settingManager = settingManager; _tenantTimeZone = tenantTimeZone;
    }

    [Authorize(AttendancePermissions.FlexibleHours.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<OvertimeMachineListDto> GetListAsync(GetOvertimeMachineListInput input)
    {
        var (people, targets, projectionAsOf) = await QueryAsync(input);
        return new OvertimeMachineListDto
        {
            TotalCount = people.Count,
            Items = people.Skip(input.SkipCount).Take(input.MaxResultCount).Select(p => p.Row).ToList(),
            Totals = Total(people, hasTarget: targets != null, projectionAsOf)
        };
    }

    [Authorize(AttendancePermissions.FlexibleHours.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<OvertimeMachineEmployeeDto> GetEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to)
    {
        var source = await _reader.ReadEmployeeAsync(employeeId, from, to);
        var dto = Fill(new OvertimeMachineEmployeeDto(), source);
        dto.HasRule = source.HasRule;
        dto.Days = source.Days.Select(d => FillDay(new OvertimeMachineDayDto(), source, d)).ToList();
        return dto;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<OvertimeMachineIssueListDto> GetIssuesAsync(GetOvertimeMachineIssuesInput input)
    {
        await CheckHrAsync();
        var days = new List<(OvertimeMachineIssueDayDto Dto, Guid? GroupId)>();
        foreach (var source in await _reader.ReadAsync(input.From, input.To))
            foreach (var day in source.Days)
            {
                var dto = FillDay(new OvertimeMachineIssueDayDto(), source, day);
                dto.EmployeeId = source.Employee.Id;
                dto.Name = source.Employee.Name;
                dto.WeComAccount = source.Employee.FindExternalId(ExternalIdProvider.WeCom);
                dto.DepartmentName = source.DepartmentName;
                days.Add((dto, day.GroupId));
            }

        // None 不是异常
        var query = days.Where(d => d.Dto.Issue != OvertimeMachineIssue.None);
        if (input.DepartmentId is { } departmentId)
        {
            var inDepartment = (await DepartmentScope.ResolveEmployeeIdsAsync(_departments, _employees, departmentId, includeSub: true)).ToHashSet();
            query = query.Where(d => inDepartment.Contains(d.Dto.EmployeeId));
        }
        if (input.AttendanceGroupId is { } groupId) query = query.Where(d => d.GroupId == groupId);
        if (input.Filter?.Trim() is { Length: > 0 } filter)
            query = query.Where(d => d.Dto.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || d.Dto.WeComAccount?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);

        var matched = query.Select(d => d.Dto).ToList();
        // 不指定原因时只看真正的异常；没有规则的天要点名才看
        var rows = matched.Where(d => input.Issue is { } issue ? d.Issue == issue : d.Issue != OvertimeMachineIssue.NoRule);
        var sorted = Sort(rows, input.Sorting, IssueSortColumns, q => q.OrderBy(d => d.Date),
            q => q.ThenBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.EmployeeId).ThenBy(d => d.Date)).ToList();
        return new OvertimeMachineIssueListDto
        {
            TotalCount = sorted.Count,
            Items = sorted.Skip(input.SkipCount).Take(input.MaxResultCount).ToList(),
            Counts = matched.GroupBy(d => d.Issue).OrderBy(g => g.Key).Select(g => new OvertimeMachineIssueCountDto { Issue = g.Key, Days = g.Count() }).ToList()
        };
    }

    [Authorize(AttendancePermissions.FlexibleHours.Export)]
    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportAsync(GetOvertimeMachineListInput input)
    {
        var (rows, targets, _) = await QueryAsync(input);
        var people = rows.Select(p => p.Source).ToList();
        var trends = rows.Where(p => p.Row.ProjectedMinutes != null)
            .ToDictionary(p => p.Row.EmployeeId, p => (p.Row.ProjectedMinutes!.Value, p.Row.TrendReached!.Value));
        return new RemoteStreamContent(OvertimeMachineWorkbook.Write(input.From, input.To, people, targets ?? new(), trends), OvertimeMachineWorkbook.FileName(input.From, input.To),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    [DisableEntityChangeTracking]
    public virtual async Task<ListResultDto<OvertimeMachinePersonDto>> GetUnassignedAsync()
    {
        await CheckHrAsync();
        // 撤回批次后没有卡的人不用对应
        return new((await ToPersonDtosAsync(await _people.GetListAsync(assigned: false))).Where(p => p.CardCount > 0).ToList());
    }

    [DisableEntityChangeTracking]
    public virtual async Task<ListResultDto<OvertimeMachinePersonDto>> GetPersonsAsync()
    {
        await CheckHrAsync();
        return new(await ToPersonDtosAsync(await _people.GetListAsync(assigned: null)));
    }

    /// <summary>刷卡人对应与异常清单带员工明细，只给有结算周期或导入权限的人；弹性时长只读角色不可见。</summary>
    private async Task CheckHrAsync()
    {
        if (!await AuthorizationService.IsGrantedAsync(AttendancePermissions.Periods.Default)
            && !await AuthorizationService.IsGrantedAsync(AttendancePermissions.Imports.Default))
            throw new AbpAuthorizationException();
    }

    [Authorize(AttendancePermissions.FlexibleHours.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<OvertimeMachineOptionsDto> GetOptionsAsync()
    {
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var groups = await _groups.GetListAsync();
        return new OvertimeMachineOptionsDto
        {
            Departments = departments.Values.Select(d => new OvertimeMachineOptionDto { Id = d.Id, Name = DepartmentPathText.Join(new[] { DepartmentPathText.Path(d.Id, departments) }) ?? d.Name }).OrderBy(o => o.Name, StringComparer.Ordinal).ThenBy(o => o.Id).ToList(),
            AttendanceGroups = groups.Select(g => new OvertimeMachineOptionDto { Id = g.Id, Name = g.Name }).OrderBy(o => o.Name, StringComparer.Ordinal).ThenBy(o => o.Id).ToList()
        };
    }

    [Authorize(AttendancePermissions.Imports.Create)]
    public virtual async Task AssignAsync(Guid personId, AssignOvertimeMachinePersonDto input)
    {
        var person = await _people.GetAsync(personId);
        if (input.EmployeeId is { } employeeId) await _employees.GetAsync(employeeId);
        person.AssignEmployee(input.EmployeeId);
        await _people.UpdateAsync(person);
    }

    [Authorize(AttendancePermissions.FlexibleHours.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<ListResultDto<OvertimeMachineRuleDto>> GetRulesAsync()
    {
        var rules = await _rules.GetListAsync();
        var names = (await _groups.GetListByIdsAsync(rules.Select(r => r.AttendanceGroupId).Distinct().ToList())).ToDictionary(g => g.Id, g => g.Name);
        return new ListResultDto<OvertimeMachineRuleDto>(rules.Select(r => ToDto(r, names.GetValueOrDefault(r.AttendanceGroupId)))
            .OrderBy(r => r.AttendanceGroupName, StringComparer.Ordinal).ThenBy(r => r.AttendanceGroupId).ThenBy(r => r.EffectiveFrom).ToList());
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task<OvertimeMachineRuleDto> SaveRuleAsync(SaveOvertimeMachineRuleDto input)
    {
        var hasAnyTime = input.StartTime != null || input.NightCutoff != null || input.MinLastPunch != null || input.LunchStart != null || input.LunchEnd != null;
        if (input.Stopped ? hasAnyTime : input.StartTime == null || input.NightCutoff == null)
            throw new BusinessException(AttendanceErrorCodes.OvertimeMachineRuleIncomplete);
        var group = await _groups.GetAsync(input.AttendanceGroupId, includeDetails: false);

        var existing = (await _rules.GetListAsync()).FirstOrDefault(r => r.AttendanceGroupId == group.Id && r.EffectiveFrom == input.EffectiveFrom);
        var rule = existing ?? new OvertimeMachineRule(GuidGenerator.Create(), CurrentTenant.Id, group.Id, input.EffectiveFrom!.Value);
        if (input.Stopped) rule.Stop();
        else rule.SetTimes(input.StartTime!.Value, input.NightCutoff!.Value, input.MinLastPunch, input.LunchStart, input.LunchEnd);
        if (existing == null) await _rules.InsertAsync(rule);
        else await _rules.UpdateAsync(rule);
        return ToDto(rule, group.Name);
    }

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task DeleteRuleAsync(Guid id) => await _rules.DeleteAsync(await _rules.GetAsync(id));

    [Authorize(AttendancePermissions.FlexibleHours.Default)]
    [DisableEntityChangeTracking]
    public virtual async Task<OvertimeMachineTargetDto> GetTargetAsync() => new() { Hours = await GetTargetHoursAsync() };

    [Authorize(AttendancePermissions.AttendanceGroups.Update)]
    public virtual async Task SetTargetAsync(OvertimeMachineTargetDto input)
    {
        if (input.Hours <= 0) throw new BusinessException(AttendanceErrorCodes.OvertimeMachineTargetInvalid);
        await _settingManager.SetForCurrentTenantAsync(AttendanceSettings.OvertimeMachineMonthlyTargetHours, input.Hours?.ToString(CultureInfo.InvariantCulture) ?? "");
    }

    private async Task<decimal?> GetTargetHoursAsync()
        => await SettingProvider.GetOrNullAsync(AttendanceSettings.OvertimeMachineMonthlyTargetHours) is { Length: > 0 } text ? decimal.Parse(text, CultureInfo.InvariantCulture) : null;

    private async Task<(List<(OvertimeMachineRowDto Row, OvertimeMachineEmployeeDays Source)> People, Dictionary<Guid, OvertimeMachineTarget>? Targets, DateOnly? ProjectionAsOf)> QueryAsync(GetOvertimeMachineListInput input)
    {
        var people = (await _reader.ReadAsync(input.From, input.To)).Select(s => (Row: Fill(new OvertimeMachineRowDto(), s), Source: s));
        if (input.DepartmentId is { } departmentId)
        {
            var inDepartment = (await DepartmentScope.ResolveEmployeeIdsAsync(_departments, _employees, departmentId, includeSub: true)).ToHashSet();
            people = people.Where(p => inDepartment.Contains(p.Row.EmployeeId));
        }
        if (input.AttendanceGroupId is { } groupId) people = people.Where(p => p.Source.AttendanceGroupId == groupId);
        if (input.HasIssue is { } hasIssue) people = people.Where(p => p.Row.IssueDays > 0 == hasIssue);
        // 按分钟比，不用显示时保留两位的小时
        if (input.Valid1HoursBelow is { } valid1) people = people.Where(p => p.Row.ThresholdTotalMinutes < valid1 * 60);
        if (input.Valid2HoursBelow is { } valid2) people = people.Where(p => p.Row.TotalMinutes < valid2 * 60);
        if (input.Filter?.Trim() is { Length: > 0 } filter)
            people = people.Where(p => p.Row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || p.Row.WeComAccount?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);

        var found = people.ToList();
        var targets = await ReadTargetsAsync(input, found.Select(p => p.Source.Employee).ToList());
        foreach (var (row, source) in found)
        {
            if (targets?.GetValueOrDefault(source.Employee.Id) is not { } target) continue;
            row.TargetHours = target.Hours;
            row.Valid1Reached = target.IsReached(row.ThresholdTotalMinutes);
            row.Valid2Reached = target.IsReached(row.TotalMinutes);
        }
        if (input.Valid1Reached is { } reached1) found = found.Where(p => p.Row.Valid1Reached == reached1).ToList();
        if (input.Valid2Reached is { } reached2) found = found.Where(p => p.Row.Valid2Reached == reached2).ToList();
        var projectionAsOf = targets != null ? await ProjectAsync(input, found, targets) : null;
        if (input.TrendReached is { } trend) found = found.Where(p => p.Row.TrendReached == trend).ToList();
        return (Sort(found, input.Sorting).ToList(), targets, projectionAsOf);
    }

    /// <summary>
    /// 推算了就返回数据截止日，不在推算范围返回空。只给当月、从 1 日查到不早于昨天、还没达标的人推算。
    /// 今天的卡可能没打完，弹性卡又是手工导入、常落后几天，已过的工作日和已有时长都只算到昨天与最晚一张卡中较早的那天；
    /// 按全员最晚一张卡截，某人最近没有卡照样算他落后。
    /// </summary>
    private async Task<DateOnly?> ProjectAsync(GetOvertimeMachineListInput input, IReadOnlyCollection<(OvertimeMachineRowDto Row, OvertimeMachineEmployeeDays Source)> found,
        IReadOnlyDictionary<Guid, OvertimeMachineTarget> targets)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var yesterday = today.AddDays(-1);
        if (input.From.Day != 1 || (input.From.Year, input.From.Month) != (today.Year, today.Month) || input.To < yesterday) return null;
        if (await _punches.GetLastDateAsync() is not { } lastCard) return null;
        var asOf = lastCard < yesterday ? lastCard : yesterday;
        if (asOf < input.From) return null;

        var missed = found.Where(p => p.Row.Valid2Reached == false).ToList();
        var progress = await _reader.ReadProgressAsync(missed.Select(p => p.Source.Employee).ToList(), input.From, asOf);
        var anyProjected = false;
        foreach (var (row, source) in missed)
        {
            if (!progress.TryGetValue(row.EmployeeId, out var counted)
                || OvertimeMachineTrend.ProjectMinutes(source.Days.Where(d => d.Date <= asOf).Sum(d => d.Minutes), counted) is not { } projected) continue;
            row.ProjectedMinutes = projected;
            row.TrendReached = targets[row.EmployeeId].IsReached(projected);
            anyProjected = true;
        }
        // 有人没达标却谁都推算不出来（截止日前还没有工作日），合计写「0 人」会误导
        return anyProjected || missed.Count == 0 ? asOf : null;
    }

    /// <summary>目标是整个自然月的，没设目标或区间跨月就没有可比的目标，返回空。</summary>
    private async Task<Dictionary<Guid, OvertimeMachineTarget>?> ReadTargetsAsync(GetOvertimeMachineListInput input, IReadOnlyCollection<Employee> employees)
    {
        var sameMonth = (input.From.Year, input.From.Month) == (input.To.Year, input.To.Month);
        return sameMonth && await GetTargetHoursAsync() is { } hours ? await _reader.ReadTargetsAsync(employees, input.From, hours) : null;
    }

    /// <summary>列名只认这里列出的，不认识的跳过，一个都不认识才用默认排序。</summary>
    private static readonly Dictionary<string, Func<OvertimeMachineRowDto, IComparable?>> SortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(OvertimeMachineRowDto.Name)] = r => r.Name,
        [nameof(OvertimeMachineRowDto.WeComAccount)] = r => r.WeComAccount,
        [nameof(OvertimeMachineRowDto.DepartmentName)] = r => r.DepartmentName,
        [nameof(OvertimeMachineRowDto.AttendanceGroupName)] = r => r.AttendanceGroupName,
        [nameof(OvertimeMachineRowDto.OvertimeDays)] = r => r.OvertimeDays,
        [nameof(OvertimeMachineRowDto.WorkdayMinutes)] = r => r.WorkdayMinutes,
        [nameof(OvertimeMachineRowDto.RestDayMinutes)] = r => r.RestDayMinutes,
        [nameof(OvertimeMachineRowDto.TotalMinutes)] = r => r.TotalMinutes,
        [nameof(OvertimeMachineRowDto.ThresholdTotalMinutes)] = r => r.ThresholdTotalMinutes,
        [nameof(OvertimeMachineRowDto.TargetHours)] = r => r.TargetHours,
        [nameof(OvertimeMachineRowDto.Valid1Reached)] = r => r.Valid1Reached,
        [nameof(OvertimeMachineRowDto.Valid2Reached)] = r => r.Valid2Reached,
        [nameof(OvertimeMachineRowDto.ProjectedMinutes)] = r => r.ProjectedMinutes,
        [nameof(OvertimeMachineRowDto.TrendReached)] = r => r.TrendReached,
        [nameof(OvertimeMachineRowDto.IssueDays)] = r => r.IssueDays,
        [nameof(OvertimeMachineRowDto.NoRuleDays)] = r => r.NoRuleDays
    };

    private static readonly Dictionary<string, Func<OvertimeMachineIssueDayDto, IComparable?>> IssueSortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(OvertimeMachineIssueDayDto.Date)] = d => d.Date,
        [nameof(OvertimeMachineIssueDayDto.Name)] = d => d.Name,
        [nameof(OvertimeMachineIssueDayDto.WeComAccount)] = d => d.WeComAccount,
        [nameof(OvertimeMachineIssueDayDto.DepartmentName)] = d => d.DepartmentName,
        [nameof(OvertimeMachineIssueDayDto.AttendanceGroupName)] = d => d.AttendanceGroupName,
        [nameof(OvertimeMachineIssueDayDto.Issue)] = d => d.Issue
    };

    private static IEnumerable<(OvertimeMachineRowDto Row, OvertimeMachineEmployeeDays Source)> Sort(
        IEnumerable<(OvertimeMachineRowDto Row, OvertimeMachineEmployeeDays Source)> people, string? sorting)
    {
        var columns = SortColumns.ToDictionary(c => c.Key, c => (Func<(OvertimeMachineRowDto Row, OvertimeMachineEmployeeDays Source), IComparable?>)(p => c.Value(p.Row)),
            StringComparer.OrdinalIgnoreCase);
        return Sort(people, sorting, columns, q => q.OrderByDescending(p => p.Row.TotalMinutes),
            q => q.ThenBy(p => p.Row.Name, StringComparer.Ordinal).ThenBy(p => p.Row.EmployeeId));
    }

    private static IEnumerable<T> Sort<T>(IEnumerable<T> items, string? sorting, IReadOnlyDictionary<string, Func<T, IComparable?>> columns,
        Func<IEnumerable<T>, IOrderedEnumerable<T>> fallback, Func<IOrderedEnumerable<T>, IOrderedEnumerable<T>> tieBreak)
    {
        // 文字按序数比，结果不随服务器区域设置变
        var comparer = Comparer<IComparable?>.Create((x, y) => x is string || y is string ? string.CompareOrdinal((string?)x, (string?)y) : Comparer<IComparable?>.Default.Compare(x, y));
        IOrderedEnumerable<T>? sorted = null;
        foreach (var segment in (sorting ?? string.Empty).Split(','))
        {
            var parts = segment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !columns.TryGetValue(parts[0], out var key)) continue;
            var descending = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
            sorted = (sorted, descending) switch
            {
                (null, true) => items.OrderByDescending(p => key(p), comparer),
                (null, false) => items.OrderBy(p => key(p), comparer),
                (_, true) => sorted.ThenByDescending(p => key(p), comparer),
                _ => sorted.ThenBy(p => key(p), comparer)
            };
        }
        return tieBreak(sorted ?? fallback(items));
    }

    private static T FillDay<T>(T day, OvertimeMachineEmployeeDays source, MachineDay d) where T : OvertimeMachineDayDto
    {
        day.Date = d.Date; day.IsWorkday = d.IsWorkday; day.Punches = d.Punches.Select(LocalText).ToList();
        day.RuleStartTime = d.RuleStartTime is { } ruleStart ? LocalText(ruleStart) : null;
        day.StartTime = d.Start is { } start ? LocalText(start) : null;
        day.EndTime = d.End is { } end ? LocalText(end) : null;
        day.Minutes = d.Minutes; day.ThresholdMinutes = d.ThresholdMinutes; day.LunchMinutes = d.LunchMinutes; day.Issue = d.Issue; day.AttendanceGroupName = source.GroupNameOf(d);
        return day;
    }

    private static T Fill<T>(T row, OvertimeMachineEmployeeDays source) where T : OvertimeMachineRowDto
    {
        row.EmployeeId = source.Employee.Id;
        row.Name = source.Employee.Name;
        row.WeComAccount = source.Employee.FindExternalId(ExternalIdProvider.WeCom);
        row.DepartmentName = source.DepartmentName;
        row.AttendanceGroupName = source.AttendanceGroupName;
        row.OvertimeDays = source.Days.Count(d => d.Minutes > 0);
        row.WorkdayMinutes = source.Days.Where(d => d.IsWorkday).Sum(d => d.Minutes);
        row.RestDayMinutes = source.Days.Where(d => !d.IsWorkday).Sum(d => d.Minutes);
        row.TotalMinutes = source.Days.Sum(d => d.Minutes);
        row.ThresholdTotalMinutes = source.Days.Sum(d => d.ThresholdMinutes);
        row.NoRuleDays = source.Days.Count(d => d.Issue == OvertimeMachineIssue.NoRule);
        row.IssueDays = source.Days.Count(d => d.Issue is not (OvertimeMachineIssue.None or OvertimeMachineIssue.NoRule));
        return row;
    }

    private static OvertimeMachineTotalsDto Total(IReadOnlyCollection<(OvertimeMachineRowDto Row, OvertimeMachineEmployeeDays Source)> people, bool hasTarget, DateOnly? projectionAsOf) => new()
    {
        People = people.Count,
        WorkdayMinutes = people.Sum(p => p.Row.WorkdayMinutes),
        RestDayMinutes = people.Sum(p => p.Row.RestDayMinutes),
        TotalMinutes = people.Sum(p => p.Row.TotalMinutes),
        ThresholdTotalMinutes = people.Sum(p => p.Row.ThresholdTotalMinutes),
        Valid1MissedPeople = hasTarget ? people.Count(p => p.Row.Valid1Reached == false) : null,
        Valid2MissedPeople = hasTarget ? people.Count(p => p.Row.Valid2Reached == false) : null,
        TrendMissedPeople = projectionAsOf != null ? people.Count(p => p.Row.TrendReached == false) : null,
        ProjectionAsOf = projectionAsOf,
        IssueDays = people.Sum(p => p.Row.IssueDays)
    };

    private async Task<List<OvertimeMachinePersonDto>> ToPersonDtosAsync(IReadOnlyCollection<OvertimeMachinePerson> people)
    {
        var stats = (await _punches.GetStatsAsync()).ToDictionary(s => s.PersonId);
        var employeeIds = people.Where(p => p.EmployeeId != null).Select(p => p.EmployeeId!.Value).Distinct().ToList();
        var employees = (await _employees.GetListByIdsAsync(employeeIds, includeDetails: true)).ToDictionary(e => e.Id);
        return people.Select(p =>
        {
            var stat = stats.GetValueOrDefault(p.Id);
            var employee = p.EmployeeId is { } id ? employees.GetValueOrDefault(id) : null;
            return new OvertimeMachinePersonDto
            {
                Id = p.Id, MachineNo = p.MachineNo, MachineName = p.MachineName, EmployeeId = p.EmployeeId,
                EmployeeName = employee?.Name, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                CardCount = stat?.Count ?? 0, FirstDate = stat?.FirstDate, LastDate = stat?.LastDate
            };
        }).ToList();
    }

    private static OvertimeMachineRuleDto ToDto(OvertimeMachineRule rule, string? groupName) => new()
    {
        Id = rule.Id, AttendanceGroupId = rule.AttendanceGroupId, AttendanceGroupName = groupName, EffectiveFrom = rule.EffectiveFrom,
        StartTime = rule.StartTime, NightCutoff = rule.NightCutoff, MinLastPunch = rule.MinLastPunch, LunchStart = rule.LunchStart, LunchEnd = rule.LunchEnd, Stopped = rule.StartTime == null
    };

    private static string LocalText(DateTime local) => local.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
}
