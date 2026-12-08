using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Schedule;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Policy;

public class AttendanceGroup : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string Code { get; private set; } = null!;
    public virtual string Name { get; private set; } = null!;
    public virtual bool IsActive { get; private set; }
    public virtual WorkPattern WorkPattern { get; private set; } = null!;
    public virtual string? HolidayCalendarCode { get; private set; }
    public virtual int? MonthlyOvertimeCapMinutes { get; private set; }
    /// <summary>补卡时限：异常出现后还有多久可以补卡，从排班窗口结束起算。
    /// 为空表示不限制补卡时间；0 表示窗口一结束就过期。限制由业务方设定，系统不预设。</summary>
    public virtual int? MakeupDeadlineHours { get; private set; }
    /// <summary>是否判罚：关闭后该组的工作日不生成异常、不计旷工分钟，迟到早退分钟照常记录（高管组等免判罚）。</summary>
    public virtual bool GenerateIssues { get; private set; }
    /// <summary>核算方式。Manual 的组只排班不核算：日结果不写、月报该人一行标人工核算、异常侧不出现。PresumedPresent 的组照写日结果，但工作日不看打卡、推定全勤，假勤只统计。
    /// 两者配置巡检都照跑。默认 System 只是「不开启」，不是业务默认值。</summary>
    public virtual SettlementMode SettlementMode { get; private set; }
    /// <summary>迟到/早退转旷工阶梯：超过宽限后按步长向上取整记旷工分钟；宽限或步长为空则该方向只记迟到/早退不转旷工。</summary>
    public virtual int? LateAbsenceGraceMinutes { get; private set; }
    public virtual int? LateAbsenceStepMinutes { get; private set; }
    public virtual int? EarlyLeaveAbsenceGraceMinutes { get; private set; }
    public virtual int? EarlyLeaveAbsenceStepMinutes { get; private set; }
    private readonly List<OvertimeRule> _overtimeRules = new();
    public virtual IReadOnlyList<OvertimeRule> OvertimeRules => _overtimeRules.AsReadOnly();

    /// <summary>组上这一版规则的生效日；为空表示从一开始就用这一版。组上始终是最新一版。</summary>
    public virtual DateOnly? RulesEffectiveFrom { get; private set; }
    private readonly List<AttendanceGroupVersion> _versions = new();
    /// <summary>比组上这一版更早的版本，按生效日升序。</summary>
    public virtual IReadOnlyList<AttendanceGroupVersion> Versions
        => _versions.OrderBy(v => v.EffectiveFrom.HasValue).ThenBy(v => v.EffectiveFrom).ToList();

    // 旧版本的只读视图：与组同 Id、同编码，规则取那一版；改动只能经由组的版本时间线
    private bool _readOnly;

    protected AttendanceGroup() { }
    public AttendanceGroup(Guid id, Guid? tenantId, string code, string name, WorkPattern pattern, IReadOnlyList<OvertimeRule> rules, int? makeupDeadlineHours = null, bool generateIssues = true, string? holidayCalendarCode = null) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        SetCode(code); SetName(name); ApplyWorkPattern(pattern); SetOvertimeRules(rules);
        SetMakeupDeadlineHours(makeupDeadlineHours); GenerateIssues = generateIssues; IsActive = true;
        HolidayCalendarCode = Check.Length(holidayCalendarCode, nameof(holidayCalendarCode), AttendanceConsts.MaxCodeLength);
    }

    public virtual AttendanceGroup SetCode(string code) { EnsureWritable(); Code = Check.NotNullOrWhiteSpace(code, nameof(code), AttendanceConsts.MaxCodeLength); ForgetViews(); return this; }
    public virtual AttendanceGroup SetName(string name) { EnsureWritable(); Name = Check.NotNullOrWhiteSpace(name, nameof(name), AttendanceConsts.MaxNameLength); return this; }
    public virtual AttendanceGroup SetActive(bool active) { EnsureWritable(); IsActive = active; ForgetViews(); return this; }
    public virtual AttendanceGroup SetWorkPattern(WorkPattern pattern) => SetPatternAndMatch(Check.NotNull(pattern, nameof(pattern)), ShiftMatch);

    /// <summary>按首次打卡匹配班次的配置；为空表示不匹配，排班只按模式。</summary>
    public virtual ShiftMatch? ShiftMatch { get; private set; }

    /// <summary>各版本模式引用的班次并上匹配候选班次，排班取班次定义时都要带上。</summary>
    public virtual IReadOnlyCollection<Guid> ReferencedShiftIds
        => ShiftIdsOf(WorkPattern, ShiftMatch).Concat(_versions.SelectMany(v => ShiftIdsOf(v.Rules.WorkPattern, v.Rules.ShiftMatch))).ToHashSet();

    /// <summary>从 <paramref name="today"/> 起会用到的班次：今天有效的那一版，连同今后才生效的版本；已被接替的旧版本不算。</summary>
    public virtual IReadOnlyCollection<Guid> ShiftIdsInUseFrom(DateOnly today)
    {
        var current = AsOf(today);
        return ShiftIdsOf(current.WorkPattern, current.ShiftMatch)
            .Concat(Timeline().Where(e => e.From > today).SelectMany(e => ShiftIdsOf(e.Rules.WorkPattern, e.Rules.ShiftMatch)))
            .ToHashSet();
    }

    /// <summary>各版本引用的节假日日历编码。</summary>
    public virtual IReadOnlyCollection<string> ReferencedCalendarCodes
        => _versions.Select(v => v.Rules.HolidayCalendarCode).Append(HolidayCalendarCode).OfType<string>().ToHashSet();

    private static IEnumerable<Guid> ShiftIdsOf(WorkPattern pattern, ShiftMatch? match)
        => pattern.ReferencedShiftIds.Concat(match?.Candidates.Select(c => c.ShiftId) ?? Enumerable.Empty<Guid>());

    public virtual AttendanceGroup SetShiftMatch(ShiftMatch? match) => SetPatternAndMatch(WorkPattern, match);

    /// <summary>模式与匹配要一起校验：分开改时，新模式配旧匹配的过渡态可能本身不合法。</summary>
    private AttendanceGroup SetPatternAndMatch(WorkPattern pattern, ShiftMatch? match)
    {
        EnsureWritable();
        if (WorkPattern.Equals(pattern) && Equals(ShiftMatch, match)) return this;
        var (previousPattern, previousMatch) = (WorkPattern, ShiftMatch);
        ApplyWorkPattern(pattern);
        ShiftMatch = match;
        try { EnsureShiftMatchFitsPattern(); }
        catch { WorkPattern = previousPattern; ShiftMatch = previousMatch; throw; }
        return InvalidateSchedules();
    }

    /// <summary>匹配只改某天用哪个班次，轮换与循环的班次序列本身已按日定死，两者叠加语义不明；固定班次模式的班次必须是候选之一，否则默认班次永远选不中。</summary>
    private void EnsureShiftMatchFitsPattern()
    {
        if (ShiftMatch == null) return;
        if (WorkPattern.Type is not (WorkPatternType.Weekly or WorkPatternType.AlternatingWeekly))
            throw new BusinessException(AttendanceErrorCodes.ShiftMatchInvalid).WithData("Reason", "PatternNotSupported");
        if (ShiftMatch.Candidates.All(c => c.ShiftId != WorkPattern.ShiftId))
            throw new BusinessException(AttendanceErrorCodes.ShiftMatchInvalid).WithData("Reason", "PatternShiftNotCandidate");
    }

    private void ApplyWorkPattern(WorkPattern pattern) => WorkPattern = Check.NotNull(pattern, nameof(pattern));

    public virtual AttendanceGroup SetHolidayCalendarCode(string? code)
    {
        EnsureWritable();
        var normalized = Check.Length(code, nameof(code), AttendanceConsts.MaxCodeLength);
        if (HolidayCalendarCode == normalized) return this;
        HolidayCalendarCode = normalized;
        return InvalidateSchedules();
    }

    /// <summary>旧版本改动不经过组上的字段，组自己察觉不到，由改版本的一方指明要重排的日子。</summary>
    internal void InvalidateSchedulesOn(IReadOnlyList<DateOnly> dates)
    {
        if (dates.Count > 0) AddLocalEvent(new ScheduleInvalidatedEto(null, dates));
    }

    /// <summary>排班模式或引用的节假日日历变了，全组排班要跟着重排。</summary>
    private AttendanceGroup InvalidateSchedules()
    {
        AddLocalEvent(new ScheduleInvalidatedEto(null));
        return this;
    }
    /// <summary>是否统计加班时长。开启要求三类加班规则齐全，起算时刻由 <see cref="AttendanceGroupManager.EnsureOvertimeReadyAsync"/> 对班次核对。</summary>
    public virtual bool OvertimeEnabled { get; private set; }

    /// <summary>这一组的天实际产生加班：开了统计加班且按系统核算（全勤推定、人工核算的组加班都是 0）。</summary>
    public bool CountsOvertime() => OvertimeEnabled && SettlementMode == SettlementMode.System;

    public virtual AttendanceGroup SetOvertimeEnabled(bool enabled)
    {
        EnsureWritable();
        if (enabled && _overtimeRules.Count != 3) throw new BusinessException(AttendanceErrorCodes.OvertimeRulesIncomplete);
        OvertimeEnabled = enabled;
        return this;
    }

    public virtual AttendanceGroup SetMonthlyOvertimeCap(int? monthlyCapMinutes) { EnsureWritable(); MonthlyOvertimeCapMinutes = monthlyCapMinutes; return this; }
    public virtual AttendanceGroup SetMakeupDeadlineHours(int? hours) { EnsureWritable(); MakeupDeadlineHours = hours.HasValue ? Check.Range(hours.Value, nameof(hours), 0, 24 * 90) : null; return this; }
    public virtual AttendanceGroup SetGenerateIssues(bool value) { EnsureWritable(); GenerateIssues = value; return this; }
    public virtual AttendanceGroup SetSettlementMode(SettlementMode mode) { EnsureWritable(); SettlementMode = mode; return this; }

    /// <summary>加班规则是业务参数：没人配就等于该组不参与加班判定，不强求建组时凑满三类。
    /// 一旦要配，仍要求三类（工作日/休息日/法定假日）各恰好一条，避免部分覆盖导致加班漏算。</summary>
    public virtual AttendanceGroup SetOvertimeRules(IReadOnlyList<OvertimeRule> rules)
    {
        EnsureWritable();
        if (rules.Count == 0)
        {
            if (OvertimeEnabled) throw new BusinessException(AttendanceErrorCodes.OvertimeRulesIncomplete);
            _overtimeRules.Clear(); return this;
        }
        var categories = rules.Select(r => r.Category).ToHashSet();
        if (rules.Count != 3 || categories.Count != 3) throw new BusinessException(AttendanceErrorCodes.OvertimeRulesIncomplete);
        _overtimeRules.Clear(); _overtimeRules.AddRange(rules.OrderBy(r => r.Category)); return this;
    }

    public virtual AttendanceGroup SetAbsenceLadder(int? lateGrace, int? lateStep, int? earlyGrace, int? earlyStep)
    {
        EnsureWritable();
        static void Validate(int? grace, int? step, string side)
        {
            if (grace is < 0 or > 1440) throw new BusinessException(AttendanceErrorCodes.AbsenceThresholdInvalid).WithData("Reason", side + "Grace");
            if (step is < 1 or > 1440) throw new BusinessException(AttendanceErrorCodes.AbsenceThresholdInvalid).WithData("Reason", side + "Step");
            if (grace.HasValue != step.HasValue) throw new BusinessException(AttendanceErrorCodes.AbsenceThresholdInvalid).WithData("Reason", side + "PairRequired");
        }
        Validate(lateGrace, lateStep, "Late");
        Validate(earlyGrace, earlyStep, "EarlyLeave");
        LateAbsenceGraceMinutes = lateGrace; LateAbsenceStepMinutes = lateStep;
        EarlyLeaveAbsenceGraceMinutes = earlyGrace; EarlyLeaveAbsenceStepMinutes = earlyStep;
        return this;
    }

    public virtual OvertimeRule RuleFor(DayKindCategory category) => _overtimeRules.First(r => r.Category == category);

    /// <summary>组上这一版的规则快照。</summary>
    public virtual AttendanceGroupRules CurrentRules() => new(
        Name, WorkPattern, HolidayCalendarCode, ShiftMatch, OvertimeEnabled, _overtimeRules.ToArray(),
        MonthlyOvertimeCapMinutes, MakeupDeadlineHours, GenerateIssues, SettlementMode,
        LateAbsenceGraceMinutes, LateAbsenceStepMinutes, EarlyLeaveAbsenceGraceMinutes, EarlyLeaveAbsenceStepMinutes);

    /// <summary>全部版本连同组上这一版，按生效日升序。</summary>
    public virtual IReadOnlyList<(DateOnly? From, AttendanceGroupRules Rules)> Timeline()
        => Versions.Select(v => (v.EffectiveFrom, v.Rules)).Append((RulesEffectiveFrom, CurrentRules())).ToList();

    /// <summary>某天有效的那一版：不早于组上这一版的生效日就是组本身，否则是旧版本的只读视图；早于所有版本的日子用最早一版。</summary>
    public virtual AttendanceGroup AsOf(DateOnly date)
    {
        if (RulesEffectiveFrom == null || date >= RulesEffectiveFrom.Value || _versions.Count == 0) return this;
        AttendanceGroupVersion? hit = null, earliest = null;
        foreach (var v in _versions)
        {
            if (earliest == null || IsEarlier(v, earliest)) earliest = v;
            if ((v.EffectiveFrom == null || v.EffectiveFrom.Value <= date) && (hit == null || IsEarlier(hit, v))) hit = v;
        }
        return (hit ?? earliest)!.ViewOf(this);
    }

    /// <summary>[from, to] 内任一天有效的那一版满足条件；含 from 当天仍在用的、更早生效的那一版。</summary>
    public virtual bool AnyVersionBetween(DateOnly from, DateOnly to, Func<AttendanceGroup, bool> predicate)
    {
        Check.NotNull(predicate, nameof(predicate));
        if (to < from) return false;
        // 区间内每一版的第一天：from 本身，加上落在 (from, to] 内的各个生效日
        var starts = Timeline().Select(e => e.From).OfType<DateOnly>().Where(d => d > from && d <= to).Prepend(from);
        return starts.Any(d => predicate(AsOf(d)));
    }

    private static bool IsEarlier(AttendanceGroupVersion a, AttendanceGroupVersion b)
        => a.EffectiveFrom == null ? b.EffectiveFrom != null : b.EffectiveFrom != null && a.EffectiveFrom.Value < b.EffectiveFrom.Value;

    /// <summary>整条时间线一次替换：最后一项写回组上，其余成为旧版本。每一项都按组的校验过一遍，任一项不合法则组保持原样。</summary>
    internal void ReplaceTimeline(IReadOnlyList<(DateOnly? From, AttendanceGroupRules Rules)> timeline)
    {
        EnsureWritable();
        Check.NotNull(timeline, nameof(timeline));
        if (timeline.Count == 0) throw new ArgumentException("An attendance group needs at least one rule version.", nameof(timeline));
        var sorted = timeline.OrderBy(e => e.From.HasValue).ThenBy(e => e.From).ToList();
        if (sorted.Select(e => e.From).Distinct().Count() != sorted.Count)
            throw new ArgumentException("Two rule versions of an attendance group cannot take effect on the same day.", nameof(timeline));

        // 先在副本上逐版套用，校验与规范化（如加班规则排序）都与直接修改组一致
        var probe = Detached(this, RulesEffectiveFrom, CurrentRules(), readOnly: false);
        var normalized = new List<AttendanceGroupVersion>(sorted.Count);
        foreach (var (from, rules) in sorted)
        {
            probe.ApplyRules(Check.NotNull(rules, nameof(timeline)));
            normalized.Add(new AttendanceGroupVersion(from, probe.CurrentRules()));
        }

        ApplyRules(normalized[^1].Rules);
        RulesEffectiveFrom = normalized[^1].EffectiveFrom;
        _versions.Clear();
        _versions.AddRange(normalized.Take(normalized.Count - 1));
    }

    private void ApplyRules(AttendanceGroupRules rules)
    {
        SetName(rules.Name);
        SetPatternAndMatch(rules.WorkPattern, rules.ShiftMatch);
        SetHolidayCalendarCode(rules.HolidayCalendarCode);
        // 关闭加班要先于清空规则，开启要晚于配齐规则
        if (!rules.OvertimeEnabled) SetOvertimeEnabled(false);
        SetOvertimeRules(rules.OvertimeRules);
        SetOvertimeEnabled(rules.OvertimeEnabled);
        SetMonthlyOvertimeCap(rules.MonthlyOvertimeCapMinutes);
        SetMakeupDeadlineHours(rules.MakeupDeadlineHours);
        SetGenerateIssues(rules.GenerateIssues);
        SetSettlementMode(rules.SettlementMode);
        SetAbsenceLadder(rules.LateAbsenceGraceMinutes, rules.LateAbsenceStepMinutes, rules.EarlyLeaveAbsenceGraceMinutes, rules.EarlyLeaveAbsenceStepMinutes);
    }

    internal static AttendanceGroup ReadOnlyView(AttendanceGroup owner, DateOnly? from, AttendanceGroupRules rules)
        => Detached(owner, from, rules, readOnly: true);

    /// <summary>不挂在仓储上的组：根上的身份字段取自 owner，规则原样取自快照，不再校验。</summary>
    private static AttendanceGroup Detached(AttendanceGroup owner, DateOnly? from, AttendanceGroupRules rules, bool readOnly)
    {
        var g = new AttendanceGroup
        {
            Id = owner.Id, TenantId = owner.TenantId, Code = owner.Code, IsActive = owner.IsActive,
            RulesEffectiveFrom = from,
            Name = rules.Name, WorkPattern = rules.WorkPattern, HolidayCalendarCode = rules.HolidayCalendarCode, ShiftMatch = rules.ShiftMatch,
            OvertimeEnabled = rules.OvertimeEnabled, MonthlyOvertimeCapMinutes = rules.MonthlyOvertimeCapMinutes,
            MakeupDeadlineHours = rules.MakeupDeadlineHours, GenerateIssues = rules.GenerateIssues, SettlementMode = rules.SettlementMode,
            LateAbsenceGraceMinutes = rules.LateAbsenceGraceMinutes, LateAbsenceStepMinutes = rules.LateAbsenceStepMinutes,
            EarlyLeaveAbsenceGraceMinutes = rules.EarlyLeaveAbsenceGraceMinutes, EarlyLeaveAbsenceStepMinutes = rules.EarlyLeaveAbsenceStepMinutes,
            _readOnly = readOnly
        };
        g._overtimeRules.AddRange(rules.OvertimeRules);
        return g;
    }

    private void EnsureWritable()
    {
        if (_readOnly) throw new InvalidOperationException("This attendance group is a read-only view of an earlier rule version; change it through the group's version timeline.");
    }

    // 视图上的编码、启用状态取自组，组上这些一变就得重建
    private void ForgetViews()
    {
        foreach (var v in _versions) v.ForgetView();
    }
}
