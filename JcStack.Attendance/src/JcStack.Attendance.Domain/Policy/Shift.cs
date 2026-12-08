using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Schedule;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Policy;

public class Shift : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string Code { get; private set; } = null!;
    public virtual string Name { get; private set; } = null!;
    public virtual ShiftType Type { get; private set; }
    public virtual int LateToleranceMinutes { get; private set; }
    public virtual int EarlyLeaveToleranceMinutes { get; private set; }
    public virtual int? RequiredPunchCount { get; private set; }
    public virtual TimeSpan? FlexInStart { get; private set; }
    public virtual TimeSpan? FlexInEnd { get; private set; }
    public virtual int? WorkDurationMinutes { get; private set; }
    public virtual TimeSpan? LunchStart { get; private set; }
    public virtual TimeSpan? LunchEnd { get; private set; }
    /// <summary>从这个时刻起算加班，可早于班次结束；为空表示该班次不产生加班。相对当日 00:00，可超 24 小时表示次日。</summary>
    public virtual TimeSpan? OvertimeStartTime { get; private set; }
    /// <summary>最早 / 最晚可打卡时刻，相对当日 00:00，可超 24 小时表示次日。决定一张卡归属哪一天；
    /// 为空表示沿用租户级容差。到岗侧只需几十分钟、下班侧要几小时，所以前后分开配。</summary>
    public virtual TimeSpan? PunchWindowStart { get; private set; }
    public virtual TimeSpan? PunchWindowEnd { get; private set; }
    /// <summary>分类色在色板里的序号（1..<see cref="AttendanceConsts.ShiftColorCount"/>），排班表与考勤组预览据此着色。
    /// 只是显示属性，不分版本；新建时由 <see cref="ShiftManager"/> 分配，0 表示还没分配。</summary>
    public virtual int ColorIndex { get; private set; }

    private IReadOnlyList<ShiftRestBreak> _restBreaks = Array.Empty<ShiftRestBreak>();
    /// <summary>班内休息段，按开始时刻升序；只有固定班能配，为空表示没有。与午休分开：午休还决定弹性班怎么拆段。</summary>
    public virtual IReadOnlyList<ShiftRestBreak> RestBreaks => _restBreaks;

    private readonly List<CheckInSegment> _segments = new();

    // EF 重新加载的拥有集合(OwnsMany)不保证顺序，这里按 Index 排序后再对外暴露
    public virtual IReadOnlyList<CheckInSegment> Segments => _segments.OrderBy(x => x.Index).ToList().AsReadOnly();

    /// <summary>班次上这一版规则的生效日；为空表示从一开始就用这一版。班次上始终是最新一版。</summary>
    public virtual DateOnly? RulesEffectiveFrom { get; private set; }
    private readonly List<ShiftVersion> _versions = new();
    /// <summary>比班次上这一版更早的版本，按生效日升序。</summary>
    public virtual IReadOnlyList<ShiftVersion> Versions
        => _versions.OrderBy(v => v.EffectiveFrom.HasValue).ThenBy(v => v.EffectiveFrom).ToList();

    // 旧版本的只读视图：与班次同 Id、同编码，规则取那一版；改动只能经由班次的版本时间线
    private bool _readOnly;

    protected Shift() { }

    private Shift(Guid id, Guid? tenantId, string code, string name, ShiftType type, int lateToleranceMinutes) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        Type = type;
        SetCode(code);
        SetName(name);
        SetLateTolerance(lateToleranceMinutes);
    }

    public static Shift CreateFixed(Guid id, Guid? tenantId, string code, string name, IReadOnlyList<CheckInSegment> segments, int lateToleranceMinutes, int earlyLeaveToleranceMinutes,
        TimeSpan? lunchStart = null, TimeSpan? lunchEnd = null, TimeSpan? punchWindowStart = null, TimeSpan? punchWindowEnd = null, IReadOnlyList<ShiftRestBreak>? restBreaks = null)
    {
        var shift = new Shift(id, tenantId, code, name, ShiftType.Fixed, lateToleranceMinutes);
        shift.SetEarlyLeaveTolerance(earlyLeaveToleranceMinutes);
        shift.ApplySegments(segments);
        shift.ApplyLunch(lunchStart, lunchEnd);
        shift.ApplyRestBreaks(restBreaks ?? Array.Empty<ShiftRestBreak>());
        shift.ApplyPunchWindow(punchWindowStart, punchWindowEnd);
        return shift;
    }

    public static Shift CreateFlexible(Guid id, Guid? tenantId, string code, string name, int requiredPunchCount, TimeSpan flexInStart, TimeSpan flexInEnd, int workDurationMinutes, TimeSpan? lunchStart, TimeSpan? lunchEnd, int lateToleranceMinutes, int earlyLeaveToleranceMinutes,
        TimeSpan? punchWindowStart = null, TimeSpan? punchWindowEnd = null)
    {
        var shift = new Shift(id, tenantId, code, name, ShiftType.Flexible, lateToleranceMinutes);
        shift.SetEarlyLeaveTolerance(earlyLeaveToleranceMinutes);
        shift.ApplyFlexible(requiredPunchCount, flexInStart, flexInEnd, workDurationMinutes, lunchStart, lunchEnd);
        shift.ApplyPunchWindow(punchWindowStart, punchWindowEnd);
        return shift;
    }

    public static Shift CreateFree(Guid id, Guid? tenantId, string code, string name, TimeSpan? punchWindowStart = null, TimeSpan? punchWindowEnd = null)
    {
        var shift = new Shift(id, tenantId, code, name, ShiftType.Free, 0);
        shift.ApplyPunchWindow(punchWindowStart, punchWindowEnd);
        return shift;
    }

    public virtual Shift SetCode(string code)
    {
        EnsureWritable();
        Code = Check.NotNullOrWhiteSpace(code, nameof(code), AttendanceConsts.MaxCodeLength);
        ForgetViews();
        return this;
    }

    public virtual Shift SetName(string name)
    {
        EnsureWritable();
        Name = Check.NotNullOrWhiteSpace(name, nameof(name), AttendanceConsts.MaxNameLength);
        return this;
    }

    public virtual Shift SetColor(int colorIndex)
    {
        EnsureWritable();
        ColorIndex = Check.Range(colorIndex, nameof(colorIndex), 1, AttendanceConsts.ShiftColorCount);
        ForgetViews();
        return this;
    }

    public virtual Shift SetLateTolerance(int minutes)
    {
        EnsureWritable();
        LateToleranceMinutes = Check.Range(minutes, nameof(minutes), 0, 240);
        return this;
    }

    public virtual Shift SetEarlyLeaveTolerance(int minutes)
    {
        EnsureWritable();
        EarlyLeaveToleranceMinutes = Check.Range(minutes, nameof(minutes), 0, 240);
        return this;
    }

    /// <summary>必须在班段 / 弹性配置与打卡窗口设好之后调用：校验要拿首段开始与打卡窗口结束比对。</summary>
    public virtual Shift SetOvertimeStartTime(TimeSpan? start)
    {
        EnsureWritable();
        // 起算早于上班时刻会把正班时间算成加班；晚于打卡窗口结束则永远不会有卡能触及
        if (start is { } s && (s < FirstSegmentStart || s >= TimeSpan.FromHours(48) || (PunchWindowEnd is { } windowEnd && s > windowEnd)))
            throw new BusinessException(AttendanceErrorCodes.ShiftSegmentsInvalid).WithData("Reason", "OvertimeStartTime");
        OvertimeStartTime = start;
        return this;
    }

    /// <summary>必须在班段 / 弹性配置设好之后调用：校验要拿 FirstSegmentStart 与 LastSegmentEnd 比对。</summary>
    public virtual Shift SetPunchWindow(TimeSpan? start, TimeSpan? end)
    {
        EnsureWritable();
        var before = (PunchWindowStart, PunchWindowEnd);
        ApplyPunchWindow(start, end);
        return before == (PunchWindowStart, PunchWindowEnd) ? this : InvalidateSchedules();
    }

    private void ApplyPunchWindow(TimeSpan? start, TimeSpan? end)
    {
        if (start.HasValue != end.HasValue) throw Invalid("Pair");
        if (start == null) { PunchWindowStart = null; PunchWindowEnd = null; return; }
        if (start < TimeSpan.Zero || end > TimeSpan.FromHours(48) || end <= start) throw Invalid("Range");
        // 自由打卡没有班段，窗口就是「一天从几点到几点」：从当天某个时刻起，最长 24 小时
        if (Type == ShiftType.Free && start >= TimeSpan.FromHours(24)) throw Invalid("Range");
        if (Type != ShiftType.Free && (start > FirstSegmentStart || end < LastSegmentEnd)) throw Invalid("NotContainingShift");
        // 次日窗口从「次日 00:00 + start」开始，本日窗口越过它就会有卡同时落进两天，排班时只能靠裁剪兜底
        if (end > start + TimeSpan.FromHours(24)) throw Invalid("OverlapsNextDay");

        PunchWindowStart = start; PunchWindowEnd = end;
    }

    private static BusinessException Invalid(string reason)
        => new BusinessException(AttendanceErrorCodes.ShiftPunchWindowInvalid).WithData("Reason", reason);

    public virtual Shift SetSegments(IReadOnlyList<CheckInSegment> segments)
    {
        EnsureWritable();
        var before = SegmentWindows();
        ApplySegments(segments);
        return before.SequenceEqual(SegmentWindows()) ? this : InvalidateSchedules();
    }

    private List<(int Index, TimeSpan Start, TimeSpan End)> SegmentWindows()
        => _segments.OrderBy(s => s.Index).Select(s => (s.Index, s.Start, s.End)).ToList();

    private void ApplySegments(IReadOnlyList<CheckInSegment> segments)
    {
        if (Type == ShiftType.Free)
            throw new BusinessException(AttendanceErrorCodes.ShiftFreeConfigInvalid).WithData("Reason", "Segments");
        if (Type != ShiftType.Fixed)
            throw new BusinessException(AttendanceErrorCodes.ShiftSegmentsInvalid);

        var ordered = segments.OrderBy(x => x.Index).ToList();
        if (ordered.Count < AttendanceConsts.MinSegments || ordered.Count > AttendanceConsts.MaxSegments)
            throw new BusinessException(AttendanceErrorCodes.ShiftSegmentsInvalid).WithData("Count", ordered.Count);

        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Index != i)
                throw new BusinessException(AttendanceErrorCodes.ShiftSegmentsInvalid).WithData("Index", ordered[i].Index);
            if (i > 0 && ordered[i].Start < ordered[i - 1].End)
                throw new BusinessException(AttendanceErrorCodes.ShiftSegmentsInvalid).WithData("Index", i);
        }

        EnsureRestBreaksFit(_restBreaks, ordered, LunchStart, LunchEnd);
        _segments.Clear();
        _segments.AddRange(ordered);
    }

    /// <summary>班次期间的休息时段。单段班次只能这样表达休息；多段班次的休息落在段与段之间，通常不必设。
    /// 为空表示班次期间没有休息。</summary>
    public virtual Shift SetLunch(TimeSpan? start, TimeSpan? end)
    {
        EnsureWritable();
        var before = (LunchStart, LunchEnd);
        ApplyLunch(start, end);
        return before == (LunchStart, LunchEnd) ? this : InvalidateSchedules();
    }

    private void ApplyLunch(TimeSpan? start, TimeSpan? end)
    {
        if (Type == ShiftType.Free && (start.HasValue || end.HasValue)) throw Rest("Free");
        if (start.HasValue != end.HasValue) throw Rest("Pair");
        if (start.HasValue && end <= start) throw Rest("Range");
        EnsureRestBreaksFit(_restBreaks, _segments, start, end);
        LunchStart = start; LunchEnd = end;
    }

    private void ApplyRestBreaks(IReadOnlyList<ShiftRestBreak> breaks)
    {
        if (Type != ShiftType.Fixed && breaks.Count > 0) throw Rest("BreakNotFixed");
        var ordered = breaks.OrderBy(b => b.Start).ToList();
        EnsureRestBreaksFit(ordered, _segments, LunchStart, LunchEnd);
        _restBreaks = ordered;
    }

    // 贴着段边的休息等于改了上下班时刻，应改班段；落在段间的休息扣不到任何工时
    private static void EnsureRestBreaksFit(IReadOnlyList<ShiftRestBreak> breaks, IReadOnlyList<CheckInSegment> segments, TimeSpan? lunchStart, TimeSpan? lunchEnd)
    {
        for (var i = 0; i < breaks.Count; i++)
        {
            var b = breaks[i];
            if (b.End <= b.Start) throw Rest("BreakRange");
            if (!segments.Any(s => b.Start > s.Start && b.End < s.End)) throw Rest("BreakOutsideSegment");
            if (i > 0 && b.Start < breaks[i - 1].End) throw Rest("BreakOverlap");
            if (b.Start < lunchEnd && b.End > lunchStart) throw Rest("BreakOverlap");
        }
    }

    /// <summary>净工时超过一个标准工作日却没扣除任何休息时拒绝保存。系统无从证明某个时段是休息，
    /// 这是合理性检查：连续在岗超过一个标准工作日不可能没有休息。必须在班段 / 弹性配置与休息都设好之后调用。</summary>
    public virtual Shift ValidateRestPeriod(int standardWorkdayMinutes)
    {
        if (Type == ShiftType.Free) return this;
        // 落在班次之外的休息既扣不到工时，也永远不会被加回期望下班时刻，却会撑大在岗跨度骗过下面的检查
        if (LunchStart is { } restStart && LunchEnd is { } restEnd && (restStart < FirstSegmentStart || restEnd > LastSegmentEnd))
            throw Rest("OutsideShift");
        if (NetWorkMinutes > standardWorkdayMinutes && OnSiteSpanMinutes - NetWorkMinutes == 0)
            throw Rest("Missing").WithData("NetWorkMinutes", NetWorkMinutes).WithData("StandardWorkdayMinutes", standardWorkdayMinutes);
        return this;
    }

    private static BusinessException Rest(string reason)
        => new BusinessException(AttendanceErrorCodes.ShiftRestPeriodInvalid).WithData("Reason", reason);

    public virtual Shift SetFlexible(int requiredPunchCount, TimeSpan flexInStart, TimeSpan flexInEnd, int workDurationMinutes, TimeSpan? lunchStart, TimeSpan? lunchEnd)
    {
        EnsureWritable();
        var before = FlexibleWindow();
        ApplyFlexible(requiredPunchCount, flexInStart, flexInEnd, workDurationMinutes, lunchStart, lunchEnd);
        return before == FlexibleWindow() ? this : InvalidateSchedules();
    }

    private (int?, TimeSpan?, TimeSpan?, int?, TimeSpan?, TimeSpan?) FlexibleWindow()
        => (RequiredPunchCount, FlexInStart, FlexInEnd, WorkDurationMinutes, LunchStart, LunchEnd);

    private void ApplyFlexible(int requiredPunchCount, TimeSpan flexInStart, TimeSpan flexInEnd, int workDurationMinutes, TimeSpan? lunchStart, TimeSpan? lunchEnd)
    {
        if (Type == ShiftType.Free)
            throw new BusinessException(AttendanceErrorCodes.ShiftFreeConfigInvalid).WithData("Reason", "Flexible");
        if (Type != ShiftType.Flexible || (requiredPunchCount != 2 && requiredPunchCount != 4) || flexInEnd <= flexInStart
            || workDurationMinutes <= 0 || workDurationMinutes > 24 * 60 || (lunchStart.HasValue != lunchEnd.HasValue) || (lunchStart.HasValue && lunchEnd <= lunchStart))
            throw new BusinessException(AttendanceErrorCodes.ShiftFlexibleConfigInvalid);

        RequiredPunchCount = requiredPunchCount;
        FlexInStart = flexInStart;
        FlexInEnd = flexInEnd;
        WorkDurationMinutes = workDurationMinutes;
        LunchStart = lunchStart;
        LunchEnd = lunchEnd;
    }

    /// <summary>决定排班窗口的配置变了，排班行要跟着重排；名称、编码、容忍分钟不影响窗口，不发事件。</summary>
    private Shift InvalidateSchedules()
    {
        AddLocalEvent(new ScheduleInvalidatedEto(null));
        return this;
    }

    /// <summary>用于排班窗口：弹性班取 FlexInStart / FlexInEnd+工时+午休；自由打卡不设班段，取自然日。</summary>
    public virtual TimeSpan FirstSegmentStart => Type switch { ShiftType.Fixed => _segments.Min(s => s.Start), ShiftType.Flexible => FlexInStart!.Value, _ => TimeSpan.Zero };

    /// <summary>净工时：固定班取班段分钟减去落在班段内的休息，弹性班取配置的工时。</summary>
    public virtual int NetWorkMinutes => Type switch
    {
        ShiftType.Fixed => (int)_segments.Sum(s => (s.End - s.Start - RestInside(s.Start, s.End)).TotalMinutes),
        ShiftType.Flexible => WorkDurationMinutes!.Value,
        _ => 0
    };

    /// <summary>一名员工当天的在岗跨度。弹性班每个人的跨度都是工时加休息，与弹性到岗窗口的宽度无关。</summary>
    public virtual int OnSiteSpanMinutes => Type switch
    {
        ShiftType.Fixed => (int)(LastSegmentEnd - FirstSegmentStart).TotalMinutes,
        ShiftType.Flexible => WorkDurationMinutes!.Value + (int)RestLength.TotalMinutes,
        _ => 0
    };

    private TimeSpan RestLength => (LunchEnd ?? TimeSpan.Zero) - (LunchStart ?? TimeSpan.Zero);

    // 休息落在段与段之间时与任何班段都不相交，减出来是零，多段班次配了休息也不会重复扣
    private TimeSpan RestInside(TimeSpan start, TimeSpan end)
    {
        var total = TimeSpan.Zero;
        foreach (var rest in _restBreaks) total += Overlap(rest.Start, rest.End);
        return LunchStart is { } lunchStart && LunchEnd is { } lunchEnd ? total + Overlap(lunchStart, lunchEnd) : total;

        TimeSpan Overlap(TimeSpan restStart, TimeSpan restEnd)
        {
            var from = start > restStart ? start : restStart;
            var to = end < restEnd ? end : restEnd;
            return to > from ? to - from : TimeSpan.Zero;
        }
    }

    public virtual TimeSpan LastSegmentEnd => Type switch
    {
        ShiftType.Fixed => _segments.Max(s => s.End),
        ShiftType.Flexible => FlexInEnd!.Value + TimeSpan.FromMinutes(WorkDurationMinutes!.Value) + ((LunchEnd ?? TimeSpan.Zero) - (LunchStart ?? TimeSpan.Zero)),
        _ => TimeSpan.FromHours(24)
    };

    /// <summary>班次上这一版的规则快照。</summary>
    public virtual ShiftRules CurrentRules() => new(
        Name, Type, Segments.ToArray(), LateToleranceMinutes, EarlyLeaveToleranceMinutes, RequiredPunchCount, FlexInStart, FlexInEnd,
        WorkDurationMinutes, LunchStart, LunchEnd, OvertimeStartTime, PunchWindowStart, PunchWindowEnd) { RestBreaks = _restBreaks };

    /// <summary>全部版本连同班次上这一版，按生效日升序。</summary>
    public virtual IReadOnlyList<(DateOnly? From, ShiftRules Rules)> Timeline()
        => Versions.Select(v => (v.EffectiveFrom, v.Rules)).Append((RulesEffectiveFrom, CurrentRules())).ToList();

    /// <summary>某天有效的那一版：不早于班次上这一版的生效日就是班次本身，否则是旧版本的只读视图；早于所有版本的日子用最早一版。</summary>
    public virtual Shift AsOf(DateOnly date)
    {
        if (RulesEffectiveFrom == null || date >= RulesEffectiveFrom.Value || _versions.Count == 0) return this;
        ShiftVersion? hit = null, earliest = null;
        foreach (var v in _versions)
        {
            if (earliest == null || IsEarlier(v, earliest)) earliest = v;
            if ((v.EffectiveFrom == null || v.EffectiveFrom.Value <= date) && (hit == null || IsEarlier(hit, v))) hit = v;
        }
        return (hit ?? earliest)!.ViewOf(this);
    }

    private static bool IsEarlier(ShiftVersion a, ShiftVersion b)
        => a.EffectiveFrom == null ? b.EffectiveFrom != null : b.EffectiveFrom != null && a.EffectiveFrom.Value < b.EffectiveFrom.Value;

    /// <summary>整条时间线一次替换：最后一项写回班次上，其余成为旧版本。每一项都按创建班次时的校验过一遍，任一项不合法则班次保持原样。
    /// 不发重排事件：哪些日子的排班变了只有改版本的一方知道，由它调 <see cref="InvalidateSchedulesOn"/>。</summary>
    internal void ReplaceTimeline(IReadOnlyList<(DateOnly? From, ShiftRules Rules)> timeline)
    {
        EnsureWritable();
        Check.NotNull(timeline, nameof(timeline));
        if (timeline.Count == 0) throw new ArgumentException("A shift needs at least one rule version.", nameof(timeline));
        var sorted = timeline.OrderBy(e => e.From.HasValue).ThenBy(e => e.From).ToList();
        if (sorted.Select(e => e.From).Distinct().Count() != sorted.Count)
            throw new ArgumentException("Two rule versions of a shift cannot take effect on the same day.", nameof(timeline));
        if (sorted.Skip(1).Any(e => e.From == null))
            throw new ArgumentException("Only the earliest rule version of a shift can be open-ended.", nameof(timeline));

        // 每一版都经工厂方法重建，校验与规范化（如班段排序）与创建班次时一致
        var normalized = new List<(DateOnly? From, ShiftRules Rules)>(sorted.Count);
        foreach (var (from, rules) in sorted)
        {
            normalized.Add((from, Build(this, Check.NotNull(rules, nameof(timeline))).CurrentRules()));
        }

        ApplyRules(normalized[^1].Rules);
        RulesEffectiveFrom = normalized[^1].From;
        _versions.Clear();
        _versions.AddRange(normalized.Take(normalized.Count - 1).Select(e => new ShiftVersion(e.From, e.Rules)));
    }

    /// <summary>按创建班次的校验把一版规则建成一个不挂仓储的班次，用于保存前的校验；不得交给仓储写入。</summary>
    internal Shift Preview(ShiftRules rules) => Build(this, Check.NotNull(rules, nameof(rules)));

    /// <summary>旧版本改动在班次上的字段里看不出来，由改版本的一方指明要重排的日子。</summary>
    internal void InvalidateSchedulesOn(IReadOnlyList<DateOnly> dates)
    {
        if (dates.Count > 0) AddLocalEvent(new ScheduleInvalidatedEto(null, dates));
    }

    private static Shift Build(Shift owner, ShiftRules r)
    {
        var shift = r.Type switch
        {
            ShiftType.Fixed => CreateFixed(owner.Id, owner.TenantId, owner.Code, r.Name, r.Segments, r.LateToleranceMinutes, r.EarlyLeaveToleranceMinutes,
                r.LunchStart, r.LunchEnd, r.PunchWindowStart, r.PunchWindowEnd),
            ShiftType.Flexible => CreateFlexible(owner.Id, owner.TenantId, owner.Code, r.Name, r.RequiredPunchCount ?? 0, r.FlexInStart ?? TimeSpan.Zero,
                r.FlexInEnd ?? TimeSpan.Zero, r.WorkDurationMinutes ?? 0, r.LunchStart, r.LunchEnd, r.LateToleranceMinutes, r.EarlyLeaveToleranceMinutes,
                r.PunchWindowStart, r.PunchWindowEnd),
            ShiftType.Free => CreateFree(owner.Id, owner.TenantId, owner.Code, r.Name, r.PunchWindowStart, r.PunchWindowEnd),
            _ => throw new BusinessException(AttendanceErrorCodes.ShiftSegmentsInvalid)
        };
        shift.ApplyRestBreaks(r.RestBreaks);
        shift.SetOvertimeStartTime(r.OvertimeStartTime);
        return shift;
    }

    /// <summary>规则原样写入，不再校验：快照要么已在 ReplaceTimeline 里校验过，要么是库里读回的。</summary>
    private void ApplyRules(ShiftRules r)
    {
        Name = r.Name; Type = r.Type;
        LateToleranceMinutes = r.LateToleranceMinutes; EarlyLeaveToleranceMinutes = r.EarlyLeaveToleranceMinutes;
        RequiredPunchCount = r.RequiredPunchCount; FlexInStart = r.FlexInStart; FlexInEnd = r.FlexInEnd; WorkDurationMinutes = r.WorkDurationMinutes;
        LunchStart = r.LunchStart; LunchEnd = r.LunchEnd; OvertimeStartTime = r.OvertimeStartTime;
        PunchWindowStart = r.PunchWindowStart; PunchWindowEnd = r.PunchWindowEnd;
        _segments.Clear();
        _segments.AddRange(r.Segments);
        _restBreaks = r.RestBreaks;
    }

    internal static Shift ReadOnlyView(Shift owner, DateOnly? from, ShiftRules rules)
    {
        var view = new Shift { Id = owner.Id, TenantId = owner.TenantId, Code = owner.Code, ColorIndex = owner.ColorIndex, RulesEffectiveFrom = from, _readOnly = true };
        view.ApplyRules(rules);
        return view;
    }

    private void EnsureWritable()
    {
        if (_readOnly) throw new InvalidOperationException("This shift is a read-only view of an earlier rule version; change it through the shift's version timeline.");
    }

    // 视图上的编码与颜色取自班次，班次上这两项一变就得重建
    private void ForgetViews()
    {
        foreach (var v in _versions) v.ForgetView();
    }
}
