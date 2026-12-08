using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Calculation;

public static class AttendanceCalculator
{
    public static DayResult Calculate(CalculationInput input)
    {
        var judged = ApplySuspension(CalculateRaw(input));
        var result = CreditExcusedMinutes(ApplyExcusal(judged, input.EmploymentBoundaryExempt ? (input.Excusal ?? AttendanceIssueFlags.None) | PenaltyFlags | AttendanceIssueFlags.ShiftMismatch : input.Excusal), judged.Figures, input)
            with { HireDayExempt = input.HireDayExempt, LeaveDayExempt = input.LeaveDayExempt };
        if (input.EmploymentBoundaryExempt) result = CreditHireDay(result, input);
        return ApplyClerkOverride(result, input.ClerkOverride?.Resolve(ClerkDayOverride.IsWorkday(input.Schedule.Kind), input.Group?.CountsOvertime() == true,
            ClerkDayOverride.RegularMinutes(input.Shift, input.Schedule, OvertimeRuleOf(input) != null, input.TenantTimeZone, result.Figures.ScheduledMinutes), ClerkDayOverride.Round(result.Figures.TotalWorkMinutes / 60m),
            result.AppliedRequests.Any(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType.HasValue && a.EffectiveMinutes > 0),
            input.WholeDayOvertime && OvertimeRuleOf(input) != null));
    }

    /// <summary>入职当天免判罚的同时按到岗算满：正班工时补到应出勤减去请假（外出、出差本就算工时）。新人当天办手续、账号未开通，常常没有卡或卡不全，
    /// 只免判罚不计工时会让计时人员少一天工时。离职当天豁免开启时同样处理。整天记加班的天正班本来就不留工时，不补；原算值留在 RawFigures。</summary>
    private static DayResult CreditHireDay(DayResult result, CalculationInput input)
    {
        if (input.Schedule.Kind != DayKind.ScheduledWorkday || (input.WholeDayOvertime && OvertimeRuleOf(input) != null)) return result;
        var f = result.Figures;
        var full = FullWorkMinutes(f);
        if (full <= f.TotalWorkMinutes) return result;
        return result with { Figures = f with { TotalWorkMinutes = full }, RawFigures = result.RawFigures ?? f };
    }

    /// <summary>到岗算满时的工时：应出勤减去请假与没免掉的判罚。外出、出差在归段时已经算进工时，不再扣。</summary>
    private static int FullWorkMinutes(DayFigures f) => f.ScheduledMinutes - f.LeaveMinutes - f.AbsentMinutes - f.LateMinutes - f.EarlyLeaveMinutes;

    /// <summary>豁免就是承认这一项没有异常：被豁免清掉的迟到、早退、旷工分钟加回工时，封顶到应出勤减去请假与没豁免的判罚。
    /// 只缺卡没有分钟可补；挂起已清零的判罚不算被豁免；整天记加班的天正班不留工时，不补。原算值留在 RawFigures。</summary>
    private static DayResult CreditExcusedMinutes(DayResult result, DayFigures judged, CalculationInput input)
    {
        if (input.Schedule.Kind != DayKind.ScheduledWorkday || (input.WholeDayOvertime && OvertimeRuleOf(input) != null)) return result;
        var f = result.Figures;
        var cleared = judged.AbsentMinutes - f.AbsentMinutes + judged.LateMinutes - f.LateMinutes + judged.EarlyLeaveMinutes - f.EarlyLeaveMinutes;
        if (cleared <= 0) return result;
        var full = FullWorkMinutes(f);
        var work = Math.Min(f.TotalWorkMinutes + cleared, full);
        if (work <= f.TotalWorkMinutes) return result;
        return result with { Figures = f with { TotalWorkMinutes = work } };
    }

    /// <summary>以文员表为准：判罚与班次不符一律清掉，再按文员那一格定工时、请假或旷工；原算值留在 RawFigures。
    /// 带事假、调休或旷工符号的，正班时长减去文员工时的部分整段记这一项，系统的请假、外出、出差都不再计；假别照系统时，系统当天的请假单按原比例调成这段时长；
    /// 只写小时的，请假、旷工照系统，但与文员工时合计不超过应出勤，超出的部分让位（外出、出差视为出勤，不受影响）。
    /// 统计加班的天加班取文员加班行，其余天加班照系统。</summary>
    private static DayResult ApplyClerkOverride(DayResult result, ClerkDayEffect? clerk)
    {
        if (clerk == null) return result;
        var raw = result.RawFigures ?? result.Figures;
        var system = result.Figures;
        var excused = ApplyExcusal(result, PenaltyFlags | AttendanceIssueFlags.ShiftMismatch);
        var figures = clerk.Overtime is { } overtime ? excused.Figures with { OvertimeMinutes = ToMinutes(overtime) } : excused.Figures;
        if (clerk.Overtime != null) excused = excused with { Overtime = null };
        var work = ToMinutes(clerk.Hours);
        // 整天记加班的天文员在岗的时长记在加班里，不进工时，但让位与剩下的时长都要按在岗算
        var present = work + ToMinutes(clerk.OnDutyOvertime);

        if (clerk.LeaveType == null && !clerk.Absent && !clerk.SystemLeaveOnly)
        {
            var room = Math.Max(0, figures.ScheduledMinutes - present);
            // 没有应出勤的天（休息日按自然日计的假）没有可让的额度，照系统
            var leave = figures.ScheduledMinutes > 0 ? Math.Min(figures.LeaveMinutes, room) : figures.LeaveMinutes;
            var absent = Math.Min(system.AbsentMinutes, Math.Max(0, room - leave));
            return excused with
            {
                Figures = figures with
                {
                    TotalWorkMinutes = work, LeaveMinutes = leave, AbsentMinutes = absent,
                    IssueFlags = absent > 0 ? figures.IssueFlags | AttendanceIssueFlags.Absent : figures.IssueFlags
                },
                AppliedRequests = CapLeave(excused.AppliedRequests, leave),
                RawFigures = raw
            };
        }

        // 带符号的剩下时长按正班分钟算，与比对同一个口径：班内加班起算之后那段本来就记加班
        var rest = Math.Max(0, clerk.RegularMinutes - present);
        var none = figures with { TotalWorkMinutes = work, LeaveMinutes = 0, OutingMinutes = 0, BusinessTripMinutes = 0, AbsentMinutes = 0, IssueFlags = AttendanceIssueFlags.None };
        if (clerk.LeaveType != null || clerk.SystemLeaveOnly)
        {
            var systemLeaves = clerk.KeepSystemLeaveType || clerk.SystemLeaveOnly
                ? excused.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType.HasValue && a.EffectiveMinutes > 0).ToList()
                : new List<AppliedRequestOutcome>();
            IReadOnlyList<AppliedRequestOutcome> leaves = systemLeaves.Count > 0 ? ScaleLeave(systemLeaves, rest)
                : rest > 0 && clerk.LeaveType is { } type ? new[] { new AppliedRequestOutcome(AppliedRequestKind.Leave, clerk.CorrectionId, type, rest, rest) } : Array.Empty<AppliedRequestOutcome>();
            return excused with { Figures = none with { LeaveMinutes = rest }, AppliedRequests = leaves, RawFigures = raw };
        }
        return excused with
        {
            Figures = none with { AbsentMinutes = rest, IssueFlags = rest > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None },
            AppliedRequests = Array.Empty<AppliedRequestOutcome>(), RawFigures = raw
        };
    }

    private static int ToMinutes(decimal hours) => (int)Math.Round(hours * 60, MidpointRounding.AwayFromZero);

    /// <summary>假别照系统时把当天各张请假单按原比例调成 <paramref name="total"/> 分钟：按累计值取整到分钟，合计正好等于 total，零头落在最后一张。</summary>
    private static IReadOnlyList<AppliedRequestOutcome> ScaleLeave(IReadOnlyList<AppliedRequestOutcome> leaves, int total)
    {
        var original = leaves.Sum(a => a.EffectiveMinutes);
        var result = new List<AppliedRequestOutcome>();
        int running = 0, assigned = 0;
        for (var i = 0; i < leaves.Count; i++)
        {
            running += leaves[i].EffectiveMinutes;
            var upTo = i == leaves.Count - 1 ? total : (int)Math.Round((decimal)running * total / original, MidpointRounding.AwayFromZero);
            var minutes = upTo - assigned;
            assigned = upTo;
            if (minutes > 0) result.Add(leaves[i] with { EffectiveMinutes = minutes });
        }
        return result;
    }

    /// <summary>请假让位后逐单按顺序扣到封顶值，月报按假别的合计与当天请假分钟一致。</summary>
    private static IReadOnlyList<AppliedRequestOutcome> CapLeave(IReadOnlyList<AppliedRequestOutcome> requests, int cap)
    {
        var left = cap;
        return requests.Select(a =>
        {
            if (a.Kind != AppliedRequestKind.Leave) return a;
            var minutes = Math.Min(a.EffectiveMinutes, left);
            left -= minutes;
            return minutes == a.EffectiveMinutes ? a : a with { EffectiveMinutes = minutes };
        }).ToList();
    }

    /// <summary>按排班判出的各项判罚。入职当天连同班次与打卡不符一起豁免（打卡、工时与申请照常，只不判异常）；班次不符时挂起的也是这几项。</summary>
    private const AttendanceIssueFlags PenaltyFlags = AttendanceIssueFlags.Late | AttendanceIssueFlags.EarlyLeave
        | AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut | AttendanceIssueFlags.Absent;

    private static DayResult CalculateRaw(CalculationInput input)
    {
        var s = input.Schedule;
        var inWindow = input.Punches.Where(p => p.PunchTimeUtc >= s.WindowStartUtc && p.PunchTimeUtc < s.WindowEndUtc).ToList();
        // 全勤推定不看打卡：作废、补卡、校准这些只影响打卡判定的处理与提示都不适用
        if (input.Group?.SettlementMode == SettlementMode.PresumedPresent) return PresumedPresent(input, inWindow.Count);
        var warnings = new List<WarningOutcome>();
        if (input.VoidedPunchIds is { Count: > 0 } voidedIds)
        {
            var voidedCount = inWindow.Count(p => voidedIds.Contains(p.Id));
            if (voidedCount > 0)
            {
                inWindow = inWindow.Where(p => !voidedIds.Contains(p.Id)).ToList();
                warnings.Add(new WarningOutcome(WarningCodes.PunchVoided, $"HR 作废了 {voidedCount} 张打卡，未计入"));
            }
        }
        if (input.ExpiredMakeupPunchIds is { Count: > 0 } expiredIds)
        {
            var expiredCount = inWindow.Count(p => expiredIds.Contains(p.Id));
            if (expiredCount > 0)
            {
                inWindow = inWindow.Where(p => !expiredIds.Contains(p.Id)).ToList();
                warnings.Add(new WarningOutcome(WarningCodes.MakeupExpired, $"补卡晚于核算截止，{expiredCount} 张未计入"));
            }
        }
        // 企微撤销补卡后打卡明细里可能还留着那张卡：以补卡审批为准，未通过的那一分钟不计入
        if (input.UnapprovedMakeupMinutes is { Count: > 0 } unapproved)
        {
            var droppedCount = inWindow.Count(p => MakeupMinutes.DropsAsUnapproved(unapproved, p));
            if (droppedCount > 0)
            {
                inWindow = inWindow.Where(p => !MakeupMinutes.DropsAsUnapproved(unapproved, p)).ToList();
                warnings.Add(new WarningOutcome(WarningCodes.MakeupNotApproved, $"补卡未通过，{droppedCount} 张同分钟的打卡未计入；如是真实打卡请人工纠正"));
            }
        }
        // 管理员校准取代了原始卡：同一侧的失效卡以校准卡为准，卡仍保存，只是不计
        var superseded = CalibrationSupersede.Resolve(inWindow);
        if (superseded.Count > 0)
        {
            inWindow = inWindow.Where(p => !superseded.Contains(p.Id)).ToList();
            warnings.Add(new WarningOutcome(WarningCodes.CalibrationSuperseded, $"{superseded.Count} 张打卡被企微管理员校准取代，未计入"));
        }
        AddExpiredRequestWarning(warnings, input);
        var normal = inWindow.Where(p => p.Kind == PunchKind.Normal).OrderBy(p => p.PunchTimeUtc).ThenBy(p => p.Id).Select(NormalizedPunch.From).ToList();

        var approvedMakeups = input.ApprovedMakeupMinutes ?? NoMinutes;
        var overtimeRule = OvertimeRuleOf(input);
        if (s.Kind != DayKind.ScheduledWorkday)
        {
            if (overtimeRule == null)
            {
                // 非上班日的补卡都是加班打卡：组没开加班统计时只留痕
                AddOvertimeMakeupWarning(warnings, normal.Count(p => approvedMakeups.Contains(p.PunchTimeUtc)));
                return NonWorkday(input, inWindow.Count, warnings);
            }
            var (restOvertime, restDetail) = NonWorkdayOvertime(input, normal, overtimeRule, warnings);
            var rest = NonWorkday(input, inWindow.Count, warnings);
            return rest with { Figures = rest.Figures with { OvertimeMinutes = restOvertime }, Overtime = restDetail };
        }

        var timeline = DayTimeline.Build(s, input.Shift, input.HalfDaySplitTime, input.TenantTimeZone, input.StandardWorkdayMinutes, input.HalfDayByWorkMinutes);
        if (timeline == null)
        {
            warnings.Add(new WarningOutcome(WarningCodes.NoShift, "工作日未指定班次"));
            return DayResult.Empty(inWindow.Count, warnings, Array.Empty<AppliedRequestOutcome>(), 0);
        }

        var cov = CoverageBuilder.Build(timeline, input.Leaves.OrderBy(x => x.Id), input.Outings.OrderBy(x => x.Id), input.Trips.OrderBy(x => x.Id), input.LeaveRules);
        if (input.Group == null) warnings.Add(new WarningOutcome(WarningCodes.GroupMissing, s.AttendanceGroupId.ToString() ?? ""));
        var th = AbsenceThresholds.From(input.Group, input.Shift!);

        var eval = Evaluate(input, timeline, cov, normal, th);
        // 已有一张满足工时的真下班卡时，比它更晚的补卡是加班打卡，不当出卡；上班一侧不对称处理
        var later = LaterMakeups(normal, approvedMakeups);
        var overtimeStart = overtimeRule == null ? null : input.Shift!.OvertimeStartTime;
        DateTime? overtimeEndMakeup = null;
        if (later.Count > 0)
        {
            var kept = normal.Where(p => !later.Contains(p.Id)).ToList();
            var withoutLater = Evaluate(input, timeline, cov, kept, th);
            if (RealCheckoutMeetsShift(withoutLater))
            {
                // 开了加班统计时这张补卡是加班的结束卡；正班仍按真下班卡判
                if (overtimeStart != null) overtimeEndMakeup = normal.Where(p => later.Contains(p.Id)).Max(p => p.PunchTimeUtc);
                else AddOvertimeMakeupWarning(warnings, later.Count);
                (eval, normal) = (withoutLater, kept);
            }
        }
        (timeline, cov) = (eval.Timeline, eval.Coverage);
        var matches = eval.Matches;
        var segments = eval.Segments;
        var used = new HashSet<Guid>(matches.SelectMany(m => m.Used).Select(p => p.Id));
        var unused = normal.Count(p => !used.Contains(p.Id));
        if (unused > 0) warnings.Add(new WarningOutcome(WarningCodes.UnusedPunches, $"{unused} 张打卡未归入任何段"));
        var reversedMakeups = timeline.IsFree ? 0 : CountMakeupsAgainstTheirTime(input, matches, segments);
        if (reversedMakeups > 0)
            warnings.Add(new WarningOutcome(WarningCodes.MakeupSideMismatch, $"补卡类型与时刻不符，{reversedMakeups} 张按时刻归入上下班"));

        var ordered = new CalculationInput(s, input.Shift, input.Group, input.Punches, input.Leaves.OrderBy(x => x.Id).ToList(), input.Outings.OrderBy(x => x.Id).ToList(), input.Trips.OrderBy(x => x.Id).ToList(),
            input.LeaveRules, input.OutingPolicy, input.TripPolicy, input.HalfDaySplitTime, input.StandardWorkdayMinutes, input.TenantTimeZone, StatedChosenLeaveIds: input.StatedChosenLeaveIds, HalfDayByWorkMinutes: input.HalfDayByWorkMinutes);
        var (applied, leave, outing, trip) = RequestDurations.Compute(ordered, timeline, cov, warnings);

        var absent = Math.Min(segments.Sum(x => x.AbsentMinutes), timeline.ScheduledMinutes);
        var flags = segments.Aggregate(AttendanceIssueFlags.None, (f, x) => f | x.Flags) | (absent > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None);
        if (!th.GenerateIssues) { flags = AttendanceIssueFlags.None; absent = 0; }
        // 自由打卡只取首末卡、不判迟到早退，卡的上下班对不上不影响结论
        else if (!timeline.IsFree && !input.ScheduleConfirmed)
        {
            if (IndicatesShiftMismatch(input, timeline, matches, segments)) flags |= AttendanceIssueFlags.ShiftMismatch;
            // 漏了一端的真夜班只剩一张反向卡，配不上对就不判不符、照常判罚：只提示，让 HR 看得到
            else if (ChosenAgainstTheirSide(input, matches).Any(p => input.StrayPunchIds?.Contains(p.Id) == true))
                warnings.Add(new WarningOutcome(WarningCodes.ReversedPunchUnpaired, "有张卡企微记的上 / 下班与它的时刻对不上（如下班时记成了上班），已按时刻算作上下班；结果不对请人工纠正"));
        }

        // 正班以应出勤封顶。自由打卡没有班段把请假隔在外面，请假也占应出勤，正班封顶到应出勤减去请假；多出的在岗只在开了加班统计时记加班
        var measured = segments.Sum(x => x.WorkMinutes);
        var work = Math.Min(measured, timeline.IsFree ? Math.Max(0, timeline.ScheduledMinutes - leave) : timeline.ScheduledMinutes);
        var (late, early) = (segments.Sum(x => x.LateMinutes), segments.Sum(x => x.EarlyLeaveMinutes));
        (applied, leave, segments) = SettleStatedChosen(applied, timeline.ScheduledMinutes - work - outing - trip, absent + late + early, segments);
        (late, early) = (segments.Sum(x => x.LateMinutes), segments.Sum(x => x.EarlyLeaveMinutes));
        if (th.GenerateIssues)
        {
            absent = Math.Min(segments.Sum(x => x.AbsentMinutes), timeline.ScheduledMinutes);
            const AttendanceIssueFlags covered = AttendanceIssueFlags.Absent | AttendanceIssueFlags.Late | AttendanceIssueFlags.EarlyLeave;
            flags = (flags & ~covered) | (segments.Aggregate(AttendanceIssueFlags.None, (f, x) => f | x.Flags) & covered) | (absent > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None);
        }
        var deduction = input.DeductRaisedLeaveFromWork ? RaisedLeaveDeduction(applied, work + outing + trip + absent + late + early - timeline.ScheduledMinutes) : 0;
        var overtime = 0;
        OvertimeDetail? overtimeDetail = null;
        // 班次不符且没被免责时，按错班算的时段站不住，不算加班也不从正班扣
        var mismatchExcused = input.EmploymentBoundaryExempt || input.Excusal?.HasFlag(AttendanceIssueFlags.ShiftMismatch) == true;
        if (overtimeRule != null && (mismatchExcused || !flags.HasFlag(AttendanceIssueFlags.ShiftMismatch)))
        {
            if (timeline.IsFree)
            {
                // 自由打卡没有加班起算时刻：封顶后多出的在岗记加班，时段取首末卡之间在岗的最后那一截
                var outcome = new OvertimeOutcome(OvertimeCalculator.LastMinutes(FreePresence(segments[0], cov), input.WholeDayOvertime ? measured : measured - work), 0);
                if (input.WholeDayOvertime) work = 0;
                (overtime, overtimeDetail) = OvertimeCalculator.Settle(outcome, overtimeRule, null);
                if (input.WholeDayOvertime) overtimeDetail = overtimeDetail with { WholeDay = true };
            }
            else if (overtimeStart is { } start)
            {
                var outcome = OvertimeCalculator.Measure(timeline, OvertimeCalculator.WorkdayPresence(segments, overtimeEndMakeup,
                        x => FillsMissingPunches(input, timeline, segments[0].CheckInUtc != null && segments[^1].CheckOutUtc != null, x.CheckInUtc != null, x.CheckOutUtc != null)),
                    LocalTime.ToUtc(timeline.Date, start, input.TenantTimeZone), restDay: input.WholeDayOvertime);
                // 整天记加班的日子正班不留工时；出勤、迟到早退、旷工照常按班次判
                work = input.WholeDayOvertime ? 0 : Math.Max(0, work - outcome.InShiftMinutes);
                (overtime, overtimeDetail) = OvertimeCalculator.Settle(outcome, overtimeRule, start);
                if (input.WholeDayOvertime) overtimeDetail = overtimeDetail with { WholeDay = true };
            }
            else warnings.Add(new WarningOutcome(WarningCodes.OvertimeStartMissing, "班次没配加班起算时刻，加班未统计"));
        }
        deduction = Math.Min(deduction, work);
        if (deduction > 0)
        {
            work -= deduction;
            warnings.Add(new WarningOutcome(WarningCodes.RaisedLeaveDeducted, $"请假多计 {deduction} 分钟，已从工时扣除"));
        }
        var figures = new DayFigures(
            TotalWorkMinutes: work,
            LeaveMinutes: leave,
            OutingMinutes: outing,
            BusinessTripMinutes: trip,
            LateMinutes: late,
            EarlyLeaveMinutes: early,
            AbsentMinutes: absent,
            ScheduledMinutes: timeline.ScheduledMinutes,
            PunchCount: inWindow.Count,
            IssueFlags: flags,
            OvertimeMinutes: overtime);
        return new DayResult(figures, segments, applied, warnings, Shift: timeline.Nominal, Overtime: overtimeDetail);
    }

    /// <summary>自由打卡的在岗时段：首卡到末卡，扣掉请假，与 <see cref="FreeShiftEvaluator"/> 算工时同一个口径。</summary>
    private static IntervalSet FreePresence(SegmentOutcome segment, Coverage cov)
        => segment is { CheckInUtc: { } first, CheckOutUtc: { } last } && first < last
            ? IntervalSet.Of(new UtcInterval(first, last)).Intersect(new UtcInterval(segment.PlannedStartUtc, segment.PlannedEndUtc)).Subtract(cov.LeaveTime)
            : IntervalSet.Empty;

    /// <summary>当天按哪行加班规则算；所在组没开加班统计时为空。</summary>
    private static OvertimeRule? OvertimeRuleOf(CalculationInput input)
        => input.Group is { OvertimeEnabled: true } group ? group.RuleFor(OvertimeCalculator.CategoryOf(input.Schedule.Kind)) : null;

    /// <summary>非工作日套本组平时的固定班次配对，只算加班：不产生段结果、不判罚。收卡仍用当天现有的窗口，
    /// 不为加班改窗口——窗口决定卡归哪一天，改了会动到已对过账的判定。</summary>
    private static (int Minutes, OvertimeDetail? Detail) NonWorkdayOvertime(CalculationInput input, IReadOnlyList<NormalizedPunch> normal, OvertimeRule rule, List<WarningOutcome> warnings)
    {
        // 弹性、自由班没有固定班段可套，配不出段内在岗
        if (input.OvertimeTemplateShift is not { Type: ShiftType.Fixed } template)
        {
            warnings.Add(new WarningOutcome(WarningCodes.OvertimeTemplateMissing, "非工作日取不到可套用的固定班次，加班未统计"));
            return (0, null);
        }
        if (template.OvertimeStartTime is not { } start)
        {
            warnings.Add(new WarningOutcome(WarningCodes.OvertimeStartMissing, "班次没配加班起算时刻，加班未统计"));
            return (0, null);
        }
        var timeline = DayTimeline.Build(input.Schedule, template, input.HalfDaySplitTime, input.TenantTimeZone, input.StandardWorkdayMinutes, input.HalfDayByWorkMinutes)!;
        var matches = FixedShiftMatcher.Match(timeline, timeline.Segments.Select(x => x.Interval).ToList(), normal, PunchSides(input));
        var present = OvertimeCalculator.RestDayPresence(matches);
        var unpaired = OvertimeCalculator.RestDayUnpaired(matches);
        if (normal.Count > 0 && present.IsEmpty)
            warnings.Add(new WarningOutcome(WarningCodes.OvertimeUnpaired, "非工作日的打卡配不成对，加班未统计"));
        else if (unpaired > 0)
            warnings.Add(new WarningOutcome(WarningCodes.OvertimePartlyUnpaired, $"非工作日有 {unpaired} 张打卡没配成对，加班可能少算"));
        var outcome = OvertimeCalculator.Measure(timeline, present, LocalTime.ToUtc(timeline.Date, start, input.TenantTimeZone), restDay: true);
        var (minutes, detail) = OvertimeCalculator.Settle(outcome, rule, start);
        return (minutes, detail with { UnpairedPunches = unpaired });
    }

    private static readonly IReadOnlySet<DateTime> NoMinutes = new HashSet<DateTime>();

    /// <summary>
    /// 排的班与实际打卡对不上，有两种迹象：
    /// 被挑作上班卡的卡自己记的是下班（或反过来），且它配上了对——没配上对的游离卡（如下班后多打的一张、早上孤零零一张失效的下班卡）说明不了排错班；
    /// 或某段没挑到上班卡，挑中的下班卡配对的那张上班卡没被挑中、落在本段期望时段中点之后，且这对卡跨不跨零点与排的班相反——人上的是另一个班（如排白班实际上中班到次日凌晨）；
    /// 跨零点一致的只是晚到，照常按缺上班卡判。
    /// 卡的上下班取企微「打卡类型」，补卡生成的卡取补卡类型；都没有的卡不参与。
    /// </summary>
    private static bool IndicatesShiftMismatch(CalculationInput input, DayTimeline timeline, IReadOnlyList<SegmentMatch> matches, IReadOnlyList<SegmentOutcome> segments)
    {
        var strays = input.StrayPunchIds ?? new HashSet<Guid>();
        if (ChosenAgainstTheirSide(input, matches).Any(p => !strays.Contains(p.Id))) return true;

        if (input.CheckInOfCheckOut is not { Count: > 0 } checkInOf) return false;
        var tz = input.TenantTimeZone;
        var scheduledCrossesMidnight = LocalTime.ToLocalDate(timeline.Segments.Max(x => x.Interval.End), tz) > timeline.Date;
        var used = matches.SelectMany(m => m.Used).Select(p => p.Id).ToHashSet();
        var punchAt = input.Punches.ToDictionary(p => p.Id, p => NormalizedPunch.From(p).PunchTimeUtc);
        var mids = segments.ToDictionary(x => x.Index, ExpectedMid);
        return matches.Any(m => m.CheckIn == null && m.CheckOut is { } o && checkInOf.TryGetValue(o.Id, out var inId)
            && !used.Contains(inId) && punchAt.TryGetValue(inId, out var inAt) && mids.TryGetValue(m.Index, out var mid) && inAt >= mid
            && (LocalTime.ToLocalDate(inAt, tz) != LocalTime.ToLocalDate(o.PunchTimeUtc, tz)) != scheduledCrossesMidnight);
    }

    /// <summary>被挑作上班卡却自己记的是下班、或被挑作下班卡却记的是上班的卡。卡的上下班取企微「打卡类型」，补卡生成的卡取补卡类型；都没有的卡不在其中。</summary>
    private static IEnumerable<NormalizedPunch> ChosenAgainstTheirSide(CalculationInput input, IReadOnlyList<SegmentMatch> matches)
    {
        var sides = PunchSides(input);
        foreach (var m in matches)
        {
            if (m.CheckIn is { } i && sides.TryGetValue(i.Id, out var inSide) && inSide == PunchType.CheckOut) yield return i;
            if (m.CheckOut is { } o && sides.TryGetValue(o.Id, out var outSide) && outSide == PunchType.CheckIn) yield return o;
        }
    }

    /// <summary>每张卡自己记的上下班：企微卡取企微「打卡类型」，补卡生成的卡取补卡类型；都没有的卡不在其中。</summary>
    private static Dictionary<Guid, PunchType> PunchSides(CalculationInput input)
    {
        var sides = new Dictionary<Guid, PunchType>();
        foreach (var p in input.Punches) if (p.WeComSide is { } side) sides[p.Id] = side;
        foreach (var (id, side) in input.MakeupPunchSides ?? new Dictionary<Guid, PunchType>()) sides[id] = side;
        return sides;
    }

    /// <summary>挑中的补卡里，补卡类型与它的时刻相反的张数：类型上班却不早于所归段期望时段中点，或类型下班却早于中点（与归段以中点分进出同一口径）。
    /// 只做提示：按位置挑卡不变；它配没配上对照常决定能不能拿来判班次不符。</summary>
    private static int CountMakeupsAgainstTheirTime(CalculationInput input, IReadOnlyList<SegmentMatch> matches, IReadOnlyList<SegmentOutcome> segments)
    {
        if (input.MakeupPunchSides is not { Count: > 0 } makeupSides) return 0;
        var mids = segments.ToDictionary(x => x.Index, ExpectedMid);
        var count = 0;
        foreach (var m in matches)
        {
            if (!mids.TryGetValue(m.Index, out var mid)) continue;
            foreach (var p in m.Used)
                if (makeupSides.TryGetValue(p.Id, out var side) && (side == PunchType.CheckIn ? p.PunchTimeUtc >= mid : p.PunchTimeUtc < mid))
                    count++;
        }
        return count;
    }

    // 整段被申请覆盖时期望时段为零宽，与归段一样退回按计划时段取中点
    private static DateTime ExpectedMid(SegmentOutcome s) => s.ExpectedStartUtc < s.ExpectedEndUtc
        ? FixedShiftMatcher.Mid(s.ExpectedStartUtc, s.ExpectedEndUtc)
        : FixedShiftMatcher.Mid(s.PlannedStartUtc, s.PlannedEndUtc);

    /// <summary>排的班与实际打卡对不上时，按这个班算出的迟到、早退、缺卡、旷工都站不住：照算但挂起，生效值清零，原算值留着。</summary>
    private static DayResult ApplySuspension(DayResult result)
    {
        if (!result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch)) return result;
        var suspended = ApplyExcusal(result, PenaltyFlags);
        return suspended with { Figures = suspended.Figures with { IssueFlags = suspended.Figures.IssueFlags | AttendanceIssueFlags.ShiftMismatch } };
    }

    /// <summary>晚于当天最后一张真卡的补卡；没有真卡时为空。真卡 = 不和已通过补卡同一分钟的打卡。</summary>
    private static HashSet<Guid> LaterMakeups(IReadOnlyList<NormalizedPunch> normal, IReadOnlySet<DateTime> approvedMakeups)
    {
        DateTime? lastReal = null;
        foreach (var p in normal) if (!approvedMakeups.Contains(p.PunchTimeUtc)) lastReal = p.PunchTimeUtc;
        if (lastReal is not { } last) return new HashSet<Guid>();
        return normal.Where(p => approvedMakeups.Contains(p.PunchTimeUtc) && p.PunchTimeUtc > last).Select(p => p.Id).ToHashSet();
    }

    /// <summary>只用真卡时最后一段已有出卡且没提前走；自由打卡没有应下班时刻，看工时是否已满当天应出勤。</summary>
    private static bool RealCheckoutMeetsShift(Evaluation e)
    {
        var last = e.Segments.MaxBy(x => x.Index)!;
        if (last.CheckOutUtc == null) return false;
        return e.Timeline.IsFree ? last.WorkMinutes >= e.Timeline.ScheduledMinutes : last.DepartureAdvanceMinutes == 0;
    }

    private static void AddOvertimeMakeupWarning(List<WarningOutcome> warnings, int count)
    {
        if (count > 0) warnings.Add(new WarningOutcome(WarningCodes.OvertimeMakeup, $"{count} 张补卡记为加班打卡，所在组没开统计加班，未计入"));
    }

    private static void AddExpiredRequestWarning(List<WarningOutcome> warnings, CalculationInput input)
    {
        if (input.ExpiredRequestCount > 0)
            warnings.Add(new WarningOutcome(WarningCodes.RequestExpired, $"假勤申请晚于核算截止，{input.ExpiredRequestCount} 条未计入"));
    }

    /// <summary>工作日推定上满班：没有迟到、早退、旷工与缺卡，工时按班次应出勤分钟；请假、外出、出差仍按组的申请策略折算，只统计。
    /// 请假时长要靠班次折算，所以工作日没有班次时照旧提示。</summary>
    private static DayResult PresumedPresent(CalculationInput input, int punchCount)
    {
        var s = input.Schedule;
        var warnings = new List<WarningOutcome>();
        AddExpiredRequestWarning(warnings, input);
        if (s.Kind != DayKind.ScheduledWorkday) return NonWorkday(input, punchCount, warnings) with { Mode = SettlementMode.PresumedPresent };

        var timeline = DayTimeline.Build(s, input.Shift, input.HalfDaySplitTime, input.TenantTimeZone, input.StandardWorkdayMinutes, input.HalfDayByWorkMinutes);
        if (timeline == null)
        {
            warnings.Add(new WarningOutcome(WarningCodes.NoShift, "工作日未指定班次"));
            return DayResult.Empty(punchCount, warnings, Array.Empty<AppliedRequestOutcome>(), 0) with { Mode = SettlementMode.PresumedPresent };
        }
        var ordered = input with { Leaves = input.Leaves.OrderBy(x => x.Id).ToList(), Outings = input.Outings.OrderBy(x => x.Id).ToList(), Trips = input.Trips.OrderBy(x => x.Id).ToList() };
        var cov = CoverageBuilder.Build(timeline, ordered.Leaves, ordered.Outings, ordered.Trips);
        var (applied, leave, outing, trip) = RequestDurations.Compute(ordered, timeline, cov, warnings);
        (applied, leave) = CapStatedChosen(applied, timeline.ScheduledMinutes - outing - trip);
        var figures = new DayFigures(
            TotalWorkMinutes: timeline.ScheduledMinutes, LeaveMinutes: leave, OutingMinutes: outing, BusinessTripMinutes: trip,
            LateMinutes: 0, EarlyLeaveMinutes: 0, AbsentMinutes: 0, ScheduledMinutes: timeline.ScheduledMinutes,
            PunchCount: punchCount, IssueFlags: AttendanceIssueFlags.None);
        return new DayResult(figures, Array.Empty<SegmentOutcome>(), applied, warnings, Mode: SettlementMode.PresumedPresent);
    }

    private sealed record Evaluation(DayTimeline Timeline, Coverage Coverage, IReadOnlyList<SegmentMatch> Matches, List<SegmentOutcome> Segments);

    private static Evaluation Evaluate(CalculationInput input, DayTimeline timeline, Coverage cov, IReadOnlyList<NormalizedPunch> normal, AbsenceThresholds th)
    {
        if (timeline.IsFree)
        {
            var (seg, m) = FreeShiftEvaluator.Evaluate(timeline, normal, cov);
            return new Evaluation(timeline, cov, new[] { m }, new List<SegmentOutcome> { seg });
        }
        if (timeline.IsFlexible)
        {
            var matches = FlexibleShiftMatcher.Match(timeline, normal);
            // 班段保持整个弹性范围供展示与判定；期望时段、半天与申请时长按当天到岗收窄后的时段算
            var planned = timeline.Segments;
            var anchored = timeline.AnchoredAt(FlexibleExpectations.Arrival(timeline, cov, matches));
            var anchoredCov = CoverageBuilder.Build(anchored, input.Leaves.OrderBy(x => x.Id), input.Outings.OrderBy(x => x.Id), input.Trips.OrderBy(x => x.Id), input.LeaveRules);
            return new Evaluation(anchored, anchoredCov, matches, EvaluateFlexible(anchored, planned, anchoredCov, matches, th));
        }
        var expected = FixedShiftMatcher.ExpectedSpans(timeline, cov);
        var fixedMatches = FixedShiftMatcher.Match(timeline, expected, normal, PunchSides(input));
        var outerPunches = fixedMatches[0].CheckIn != null && fixedMatches[^1].CheckOut != null;
        return new Evaluation(timeline, cov, fixedMatches,
            timeline.Segments.Select(seg => SegmentEvaluator.Evaluate(seg, expected[seg.Index].Start, expected[seg.Index].End, fixedMatches[seg.Index], cov, cov.All, timeline.RestSet, th,
                FillsMissingPunches(input, timeline, outerPunches, fixedMatches[seg.Index].CheckIn != null, fixedMatches[seg.Index].CheckOut != null))).ToList());
    }

    /// <summary>这一段缺的卡按班段边界补齐来算工时，只限固定班，两条规则各管各的：
    /// 有卡但缺了一头的班段（恰好一张卡）看 <see cref="CalculationInput.SegmentWorkByOnePunch"/>；
    /// 多段班首段上班卡与末段下班卡都在时看 <see cref="CalculationInput.MultiSegmentWorkByOuterPunches"/>，连中间一张卡都没有的段也补。
    /// 两条都不适用的段不补：一张卡都没有的照旧记旷工。</summary>
    private static bool FillsMissingPunches(CalculationInput input, DayTimeline timeline, bool outerPunches, bool checkIn, bool checkOut)
    {
        if (timeline.IsFree || timeline.IsFlexible) return false;
        if (input.SegmentWorkByOnePunch && checkIn != checkOut) return true;
        return timeline.Segments.Count > 1 && input.MultiSegmentWorkByOuterPunches && outerPunches;
    }

    /// <summary>套用 HR 判定的豁免：只清掉被豁免的标志与对应分钟，工时与申请照旧；缺卡类只清标志，没有分钟可归零。
    /// 段上同样清掉——月报的迟到、早退、缺卡次数按段数，只改日合计会让豁免过的那次照样计数。
    /// 豁免旷工是认定这天不追究缺勤，缺卡一并不判；迟到、早退要单独勾。
    /// 到岗延迟、离岗提前是判罚前的原始量，不在豁免范围内。</summary>
    private static DayResult ApplyExcusal(DayResult result, AttendanceIssueFlags? excused)
    {
        if (excused is not { } flags || flags == AttendanceIssueFlags.None) return result;
        if (flags.HasFlag(AttendanceIssueFlags.Absent)) flags |= AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut;
        var current = result.Figures;
        var remaining = current.IssueFlags & ~flags;
        if (remaining == current.IssueFlags) return result;

        var effective = current with
        {
            IssueFlags = remaining,
            LateMinutes = flags.HasFlag(AttendanceIssueFlags.Late) ? 0 : current.LateMinutes,
            EarlyLeaveMinutes = flags.HasFlag(AttendanceIssueFlags.EarlyLeave) ? 0 : current.EarlyLeaveMinutes,
            AbsentMinutes = flags.HasFlag(AttendanceIssueFlags.Absent) ? 0 : current.AbsentMinutes
        };
        var segments = result.Segments.Select(s => s with
        {
            Flags = s.Flags & ~flags,
            LateMinutes = flags.HasFlag(AttendanceIssueFlags.Late) ? 0 : s.LateMinutes,
            EarlyLeaveMinutes = flags.HasFlag(AttendanceIssueFlags.EarlyLeave) ? 0 : s.EarlyLeaveMinutes,
            AbsentMinutes = flags.HasFlag(AttendanceIssueFlags.Absent) ? 0 : s.AbsentMinutes
        }).ToList();
        // 挂起之后再豁免时，原算值仍是最初按排班算的那份
        return result with { Figures = effective, Segments = segments, RawFigures = result.RawFigures ?? current };
    }

    private static List<SegmentOutcome> EvaluateFlexible(DayTimeline t, IReadOnlyList<PlannedSegment> planned, Coverage cov, IReadOnlyList<SegmentMatch> matches, AbsenceThresholds th)
    {
        var (start, end) = FlexibleExpectations.Compute(t, cov, matches);
        // 期望时段往后累计时跳过了请假 / 出差，夹在时段里的那几段假要在判定时一并扣掉，否则会被当成缺勤
        var unnetted = cov.All;
        if (planned.Count == 1) return new List<SegmentOutcome> { SegmentEvaluator.Evaluate(planned[0], start, end, matches[0], cov, unnetted, t.RestSet, th) };

        var split0 = planned[0].Interval.End; var split1 = planned[1].Interval.Start;
        var end0 = end < split0 ? end : split0; var start1 = start > split1 ? start : split1;
        return new List<SegmentOutcome>
        {
            SegmentEvaluator.Evaluate(planned[0], start > end0 ? end0 : start, end0, matches[0], cov, unnetted, t.RestSet, th),
            SegmentEvaluator.Evaluate(planned[1], start1, end < start1 ? start1 : end, matches[1], cov, unnetted, t.RestSet, th)
        };
    }

    /// <summary>HR 选了以企微时长为准的请假封顶到当天没被工时、外出、出差占的班内时间（<paramref name="free"/>）。比只填空着的时间多出来的部分
    /// 按段依次冲掉旷工、迟到、早退——HR 认了企微的时长，单据没写到的那截就不再罚；分钟冲到零时段上对应的标志一起去掉，缺卡标志不动。
    /// <paramref name="penalised"/> 是当天的旷工、迟到、早退合计。</summary>
    private static (IReadOnlyList<AppliedRequestOutcome> Applied, int Leave, List<SegmentOutcome> Segments) SettleStatedChosen(
        IReadOnlyList<AppliedRequestOutcome> applied, int free, int penalised, List<SegmentOutcome> segments)
    {
        var (_, unpenalised) = CapStatedChosen(applied, free - penalised);
        var (capped, leave) = CapStatedChosen(applied, free);
        var cover = leave - unpenalised;
        if (cover <= 0) return (capped, leave, segments);
        var settled = segments.Select(x => x with { AbsentMinutes = Take(x.AbsentMinutes, ref cover) }).ToList();
        settled = settled.Select(x => x with { LateMinutes = Take(x.LateMinutes, ref cover) }).ToList();
        settled = settled.Select(x => x with { EarlyLeaveMinutes = Take(x.EarlyLeaveMinutes, ref cover) }).ToList();
        settled = settled.Select(x => x with { Flags = x.Flags
            & ~(x.AbsentMinutes == 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None)
            & ~(x.LateMinutes == 0 ? AttendanceIssueFlags.Late : AttendanceIssueFlags.None)
            & ~(x.EarlyLeaveMinutes == 0 ? AttendanceIssueFlags.EarlyLeave : AttendanceIssueFlags.None) }).ToList();
        return (capped, leave, settled);

        static int Take(int minutes, ref int cover)
        {
            var taken = Math.Min(minutes, cover);
            cover -= taken;
            return minutes - taken;
        }
    }

    /// <summary>HR 选了以企微时长为准的请假封顶到 <paramref name="free"/> 分钟，
    /// 其余请假先占，同一段时间不记两遍。系统算的请假本就按时段去重，不受此限。</summary>
    private static (IReadOnlyList<AppliedRequestOutcome> Applied, int Leave) CapStatedChosen(IReadOnlyList<AppliedRequestOutcome> applied, int free)
    {
        var leaves = applied.Where(a => a.Kind == AppliedRequestKind.Leave);
        if (!leaves.Any(a => a.StatedPreferred)) return (applied, leaves.Sum(a => a.EffectiveMinutes));
        var room = free - leaves.Where(a => !a.StatedPreferred).Sum(a => a.EffectiveMinutes);
        var capped = new List<AppliedRequestOutcome>();
        foreach (var a in applied)
        {
            if (!a.StatedPreferred) { capped.Add(a); continue; }
            var eff = Math.Clamp(room, 0, a.EffectiveMinutes);
            room -= eff;
            capped.Add(a with { EffectiveMinutes = eff });
        }
        return (capped, capped.Where(a => a.Kind == AppliedRequestKind.Leave).Sum(a => a.EffectiveMinutes));
    }

    /// <summary>当天合计超过应出勤时要从工时里扣的分钟，最多扣到各张请假取整、起步多计的分钟。班外照单据计入的不占应出勤；以企微时长为准的单没有多计。
    /// <paramref name="excessWithoutLeave"/> 是工时与迟到、早退、旷工、外出、出差合计减应出勤：缺勤的分钟本来就不在工时里，不算进来会把请假多计的抵掉。</summary>
    private static int RaisedLeaveDeduction(IReadOnlyList<AppliedRequestOutcome> applied, int excessWithoutLeave)
    {
        var leaves = applied.Where(a => a.Kind == AppliedRequestKind.Leave).ToList();
        var raised = leaves.Where(a => !a.StatedPreferred).Sum(a => Math.Max(0, a.EffectiveMinutes - a.RawMinutes));
        var inShift = leaves.Sum(a => a.StatedPreferred ? a.EffectiveMinutes : a.EffectiveMinutes - a.OutsideShiftMinutes);
        return Math.Clamp(excessWithoutLeave + inShift, 0, raised);
    }

    /// <summary>非工作日：不核算段；只有按自然日计的假别记一条申请，时长取标准工作日分钟。</summary>
    private static DayResult NonWorkday(CalculationInput input, int punchCount, List<WarningOutcome> warnings)
    {
        var applied = new List<AppliedRequestOutcome>();
        foreach (var l in input.Leaves.OrderBy(x => x.Id))
        {
            if (l.DateFrom > input.Schedule.Date || l.DateTo < input.Schedule.Date) continue;
            var rule = input.LeaveRules.GetValueOrDefault(l.LeaveType) ?? LeaveRule.Unconfigured;
            if (rule.Basis == LeaveDurationBasis.CalendarDays)
                applied.Add(new AppliedRequestOutcome(AppliedRequestKind.Leave, l.Id, l.LeaveType, input.StandardWorkdayMinutes, input.StandardWorkdayMinutes));
        }
        return DayResult.Empty(punchCount, warnings, applied, applied.Sum(a => a.EffectiveMinutes));
    }
}
