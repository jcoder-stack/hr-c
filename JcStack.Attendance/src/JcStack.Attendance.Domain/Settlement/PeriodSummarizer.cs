using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>员工周期汇总：旷工/请假/外出/出差分钟各自按当日基数（当日排班分钟，无则回落标准工作日分钟）折天、单日封顶 1 天后在周期内求和四舍五入；外出、出差视为出勤，不减实际出勤天；全勤推定的日子请假不扣实际出勤。
/// 开了「法定假计入出勤」时，排班里的法定假每天计 1 天应出勤与已核算（当天本来是否上班都算）。实际出勤只算真正上班的部分，法定假与请假都不含；
/// 总出勤 = 实际出勤 + 法定假 + 设置里算出勤的假别的请假，应出勤 − 总出勤即缺勤。
/// 开了「入离职当月应出勤按整月」时，周期内不在职的日子按本人考勤组的规律补进应出勤与已核算（法定假是否计入同上），不计出勤，落在缺勤里。
/// 开了「应出勤按考勤组标准规律」时，个人调过班的日子按本组规律本该是什么日来数应出勤（调成休息的仍算一天应出勤，调成上班的不多算），出勤与判罚仍照实际排班。
/// 实际出勤只从已核算的工作日里扣：还没核算的日子（未到、没有打卡数据）既不算出勤也不算旷工。
/// 班次与打卡不符还没处理的天整天不计（出勤、工时、请假、外出、出差都不算），另计待处理天数；按打卡匹配没匹配上的天（无上班卡）同样整天不计，另计无上班卡天数，全勤推定的日子除外。</summary>
public static class PeriodSummarizer
{
    public static decimal ToDays(int minutes, int standardWorkdayMinutes)
        => standardWorkdayMinutes <= 0 ? 0m : Math.Round(minutes / (decimal)standardWorkdayMinutes, 2, MidpointRounding.AwayFromZero);

    /// <summary>一天的分钟数占当日基数的比例，封顶 1 天；没有班次分钟的日（休息日请假）按标准工作日折。
    /// 月报与纠正抽屉共用这一处，否则抽屉报 1.19 天而月报报 1 天。</summary>
    public static decimal DayShare(int minutes, int scheduledMinutes, int standardWorkdayMinutes)
    {
        var basis = scheduledMinutes > 0 ? scheduledMinutes : (standardWorkdayMinutes > 0 ? standardWorkdayMinutes : 1);
        return Math.Min(1m, minutes / (decimal)basis);
    }

    public static SummaryResult Summarize(SummaryInput input)
    {
        var std = input.StandardWorkdayMinutes;
        var workdays = input.Schedules.Where(s => s.Kind == DayKind.ScheduledWorkday).Select(s => s.Date).ToHashSet();
        var allDays = input.Days.OrderBy(d => d.Date).ToList();
        bool Counts(DayKind kind) => kind is DayKind.ScheduledWorkday or DayKind.PaidRestDay || (input.Credit.PublicHolidays && kind == DayKind.PublicHoliday);
        var pending = allDays.Where(d => IsShiftMismatchPending(d, workdays)).ToList();
        var days = allDays.Except(pending).ToList();

        var absent = days.Sum(d => d.Figures.AbsentMinutes); var leave = days.Sum(d => d.Figures.LeaveMinutes);
        var outing = days.Sum(d => d.Figures.OutingMinutes); var trip = days.Sum(d => d.Figures.BusinessTripMinutes);
        var segments = days.SelectMany(d => d.Segments).ToList();

        // 每天按自己的班次分钟折天，整日旷工恰好 1 天
        decimal DayShare(int minutes, AttendanceDay d) => PeriodSummarizer.DayShare(minutes, d.Figures.ScheduledMinutes, std);
        static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
        static int CreditedMinutes(AttendanceDay d, IReadOnlySet<Request.LeaveType> credited) => Math.Min(d.Figures.LeaveMinutes, d.AppliedRequests
            .Where(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType is { } type && credited.Contains(type)).Sum(a => a.EffectiveMinutes));
        // 整月与周一至五同一套算法，只差参与的日期与算出勤的假别；先求和再四舍五入
        Attendance Tally(Func<DateOnly, bool> on, IReadOnlySet<Request.LeaveType> credited)
        {
            var counted = days.Where(d => on(d.Date)).ToList();
            // 全勤推定的日子请假只统计，不从实际出勤里扣；其余日子按「已核算 − 旷工 − 请假」
            var deductible = counted.Where(d => d.SettlementMode != SettlementMode.PresumedPresent).ToList();
            var deductedLeaveDays = Round(deductible.Sum(d => DayShare(d.Figures.LeaveMinutes, d)));
            return new Attendance(
                Workdays: workdays.Count(on),
                Calculated: allDays.Count(d => workdays.Contains(d.Date) && on(d.Date)),
                Holidays: input.Credit.PublicHolidays ? input.Schedules.Count(s => s.Kind == DayKind.PublicHoliday && on(s.Date)) : 0,
                PaidRest: input.Schedules.Count(s => s.Kind == DayKind.PaidRestDay && on(s.Date)),
                NotEmployed: input.NotEmployedDayKinds.Count(x => on(x.Date) && Counts(x.Kind)),
                Adjustment: input.Schedules.Where(s => on(s.Date)).Sum(s => input.GroupPatternKindsOfAdjustedDays.TryGetValue(s.Date, out var standard)
                    ? (Counts(standard) ? 1 : 0) - (Counts(s.Kind) ? 1 : 0) : 0),
                Pending: pending.Count(d => on(d.Date)),
                AbsentDays: Round(counted.Sum(d => DayShare(d.Figures.AbsentMinutes, d))),
                DeductedLeaveDays: deductedLeaveDays,
                CreditedLeaveDays: deductedLeaveDays - Round(deductible.Sum(d => DayShare(d.Figures.LeaveMinutes - CreditedMinutes(d, credited), d))));
        }
        var month = Tally(_ => true, input.Credit.LeaveTypes);
        var weekday = Tally(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday), input.Credit.WeekdayLeaveTypes ?? input.Credit.LeaveTypes);
        var leaveDays = Round(days.Sum(d => DayShare(d.Figures.LeaveMinutes, d)));
        var outingDays = Round(days.Sum(d => DayShare(d.Figures.OutingMinutes, d)));
        var tripDays = Round(days.Sum(d => DayShare(d.Figures.BusinessTripMinutes, d)));
        // 同日同类型的多条请假先合并再按当日基数封顶 1 天，避免拆成多条各自封顶后叠加超过当日实际占比
        var byType = days.SelectMany(d => d.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType.HasValue).Select(a => (Day: d, Type: a.LeaveType!.Value, a.EffectiveMinutes)))
            .GroupBy(x => (x.Day.Date, x.Type)).Select(g => (g.Key.Type, Minutes: g.Sum(x => x.EffectiveMinutes), Share: DayShare(g.Sum(x => x.EffectiveMinutes), g.First().Day)))
            .GroupBy(x => x.Type).OrderBy(g => g.Key).Select(g => new LeaveTypeMinutes(g.Key, g.Sum(x => x.Minutes), Round(g.Sum(x => x.Share)))).ToList();

        // 有核对后的逐日数就用它（申请、手填的天不一定有日结果），否则取系统按打卡算的
        var overtime = input.ReviewedOvertimeMinutes ?? days.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Sum(d => d.Figures.OvertimeMinutes));
        int Overtime(Func<DayOfWeek, bool> on) => overtime.Where(x => on(x.Key.DayOfWeek)).Sum(x => x.Value);

        var figures = new SummaryFigures(
            ScheduledDays: month.ScheduledDays,
            CalculatedDays: month.CalculatedDays,
            IssueDays: allDays.Count(d => d.Figures.IssueFlags != AttendanceIssueFlags.None),
            TotalWorkMinutes: days.Sum(d => d.Figures.TotalWorkMinutes),
            AbsentMinutes: absent,
            AbsentDays: month.AbsentDays,
            LeaveMinutes: leave,
            LeaveDays: leaveDays,
            OutingMinutes: outing,
            OutingDays: outingDays,
            BusinessTripMinutes: trip,
            BusinessTripDays: tripDays,
            ActualWorkDays: month.ActualWorkDays,
            LateCount: segments.Count(s => s.LateMinutes > 0),
            LateMinutes: days.Sum(d => d.Figures.LateMinutes),
            EarlyLeaveCount: segments.Count(s => s.EarlyLeaveMinutes > 0),
            EarlyLeaveMinutes: days.Sum(d => d.Figures.EarlyLeaveMinutes),
            MissingCheckInCount: segments.Count(s => s.Flags.HasFlag(AttendanceIssueFlags.MissingCheckIn)),
            MissingCheckOutCount: segments.Count(s => s.Flags.HasFlag(AttendanceIssueFlags.MissingCheckOut)),
            OvertimeMinutes: overtime.Values.Sum(),
            MakeupCount: allDays.Sum(d => d.MakeupCount),
            ShiftMismatchPendingDays: pending.Count,
            PublicHolidayDays: month.Holidays,
            CreditedLeaveDays: month.CreditedLeaveDays,
            NotEmployedDays: month.NotEmployed,
            ScheduleAdjustmentDays: month.Adjustment,
            PaidRestDays: month.PaidRest,
            WeekdayScheduledDays: weekday.ScheduledDays,
            WeekdayActualWorkDays: weekday.ActualWorkDays,
            WeekdayTotalAttendanceDays: weekday.TotalAttendanceDays,
            WeekdayOvertimeMinutes: Overtime(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday)),
            SaturdayOvertimeMinutes: Overtime(d => d == DayOfWeek.Saturday),
            SundayOvertimeMinutes: Overtime(d => d == DayOfWeek.Sunday));
        return new SummaryResult(figures, byType);
    }

    /// <summary>迟到、早退的天数（一天多段只算 1 天），与 <see cref="Summarize"/> 跳过同样的待处理天；企微「迟到次数」按天计，与它对账用。</summary>
    public static (int LateDays, int EarlyDays) LateEarlyDays(IEnumerable<EmployeeDaySchedule> schedules, IEnumerable<AttendanceDay> days)
    {
        var workdays = schedules.Where(s => s.Kind == DayKind.ScheduledWorkday).Select(s => s.Date).ToHashSet();
        var counted = days.Where(d => !IsShiftMismatchPending(d, workdays)).ToList();
        return (counted.Count(d => d.Figures.LateMinutes > 0), counted.Count(d => d.Figures.EarlyLeaveMinutes > 0));
    }

    /// <summary>这一天是否班次与打卡不符待处理：按当前排班是工作日、生效值仍带 <see cref="AttendanceIssueFlags.ShiftMismatch"/>。
    /// 逐单「本月计入」要跳过同样的天，与月度汇总一致。</summary>
    public static bool IsShiftMismatchPending(AttendanceDay d, ISet<DateOnly> workdays)
        => workdays.Contains(d.Date) && d.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch);

    /// <summary>一段日期里构成应出勤、实际出勤与总出勤的各项；口径与 <see cref="SummaryFigures"/> 同名数字一致。</summary>
    private readonly record struct Attendance(int Workdays, int Calculated, int Holidays, int PaidRest, int NotEmployed, int Adjustment, int Pending,
        decimal AbsentDays, decimal DeductedLeaveDays, decimal CreditedLeaveDays)
    {
        public int ScheduledDays => Workdays + Holidays + PaidRest + NotEmployed + Adjustment;
        public int CalculatedDays => Calculated + Holidays + PaidRest + NotEmployed + Adjustment;
        public decimal ActualWorkDays => Math.Max(0m, Calculated - AbsentDays - DeductedLeaveDays - Pending);
        public decimal TotalAttendanceDays => ActualWorkDays + Holidays + CreditedLeaveDays + PaidRest;
    }
}
