using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Schedule;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Policy;

public class HolidayCalendar : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string Code { get; private set; } = null!;
    public virtual int Year { get; private set; }
    public virtual string Name { get; private set; } = null!;
    public virtual bool IsActive { get; private set; }
    public virtual bool IsDefault { get; private set; }

    private readonly List<HolidayEntry> _entries = new();
    public virtual IReadOnlyList<HolidayEntry> Entries => _entries.AsReadOnly();

    private readonly List<HolidayExclusion> _exclusions = new();
    /// <summary>业务上明确「这天不是节假日」的日期。与「还没填」不同——后者在库里什么都没有。</summary>
    public virtual IReadOnlyList<HolidayExclusion> Exclusions => _exclusions.AsReadOnly();

    protected HolidayCalendar() { }

    public HolidayCalendar(Guid id, Guid? tenantId, string code, int year, string name, bool isActive = true) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        Code = Check.NotNullOrWhiteSpace(code, nameof(code), AttendanceConsts.MaxCodeLength);
        Year = Check.Range(year, nameof(year), 2000, 2100);
        SetName(name);
        IsActive = isActive;
    }

    public virtual HolidayCalendar SetCode(string code)
    {
        Code = Check.NotNullOrWhiteSpace(code, nameof(code), AttendanceConsts.MaxCodeLength);
        return this;
    }

    public virtual HolidayCalendar SetName(string name)
    {
        Name = Check.NotNullOrWhiteSpace(name, nameof(name), AttendanceConsts.MaxNameLength);
        return this;
    }

    /// <summary>停用即不再是默认：「每年一本默认」的唯一索引不看启用状态，停用日历留着标记会挡住同年另设默认。
    /// 重新启用不恢复默认，由 HR 另设。</summary>
    public virtual HolidayCalendar SetActive(bool active)
    {
        if (IsActive == active) return this;
        IsActive = active;
        if (!active) IsDefault = false;
        return InvalidateSchedules();
    }

    public virtual HolidayCalendar SetDefault(bool value)
    {
        if (IsDefault == value) return this;
        IsDefault = value;
        return InvalidateSchedules();
    }

    public virtual HolidayCalendar ReplaceEntries(
        IEnumerable<(DateOnly Date, HolidayEntryType Type, string? Description, HolidayEntrySource Source)> entries,
        IEnumerable<DateOnly>? exclusions = null)
    {
        var list = entries.ToList();
        var changed = ChangedDates(list);
        ApplyEntries(list, exclusions);
        // 生成器只加载启用的日历，停用日历的条目改了不影响任何人
        if (changed.Count > 0 && IsActive)
            AddLocalEvent(new ScheduleInvalidatedEto(Year, changed));
        return this;
    }

    /// <summary>替换成 <paramref name="entries"/> 后条目类型会变的日期（含新增、删除），升序。
    /// 排班只经 <see cref="FindEntry"/> 看每天的类型，说明、来源不影响排班；排除对生成器而言与「没有条目」相同，也不进比较。</summary>
    public virtual List<DateOnly> ChangedDates(
        IEnumerable<(DateOnly Date, HolidayEntryType Type, string? Description, HolidayEntrySource Source)> entries)
    {
        var after = new Dictionary<DateOnly, HolidayEntryType>();
        foreach (var e in entries) after[e.Date] = e.Type;   // 与 ApplyEntries 一致：同日后者覆盖前者
        var before = _entries.ToDictionary(e => e.Date, e => e.Type);

        return before.Keys.Union(after.Keys)
            .Where(d => !before.TryGetValue(d, out var b) || !after.TryGetValue(d, out var a) || a != b)
            .Order()
            .ToList();
    }

    private void ApplyEntries(
        IEnumerable<(DateOnly Date, HolidayEntryType Type, string? Description, HolidayEntrySource Source)> entries,
        IEnumerable<DateOnly>? exclusions)
    {
        var map = new Dictionary<DateOnly, HolidayEntry>();
        foreach (var (date, type, desc, source) in entries)
        {
            CheckInYear(date);
            map[date] = new HolidayEntry(date, type, desc, source);   // 同日后者覆盖前者
        }

        var excluded = new SortedSet<DateOnly>();
        foreach (var date in exclusions ?? [])
        {
            CheckInYear(date);
            // 同一天不能既是节假日又被排除：条目说了算，排除多半是没跟着清掉的旧记录
            if (!map.ContainsKey(date)) excluded.Add(date);
        }

        _entries.Clear();
        _entries.AddRange(map.Values.OrderBy(e => e.Date));
        _exclusions.Clear();
        _exclusions.AddRange(excluded.Select(d => new HolidayExclusion(d)));
    }

    private void CheckInYear(DateOnly date)
    {
        if (date.Year != Year)
            throw new BusinessException(AttendanceErrorCodes.HolidayEntryDateOutOfYear).WithData("Date", date).WithData("Year", Year);
    }

    /// <summary>启用状态或默认标记变了，落在日历年度内的排班要跟着重排。</summary>
    private HolidayCalendar InvalidateSchedules()
    {
        AddLocalEvent(new ScheduleInvalidatedEto(Year));
        return this;
    }

    public virtual HolidayEntry? FindEntry(DateOnly date) => _entries.FirstOrDefault(e => e.Date == date);
}
