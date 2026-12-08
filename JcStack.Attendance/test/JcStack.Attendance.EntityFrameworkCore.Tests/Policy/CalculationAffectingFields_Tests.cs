using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class CalculationAffectingFields_Tests
{
    [Fact]
    public void Group_Changes_Affect_Calculation_Only_Through_Calculation_Fields()
    {
        var group = SampleGroup();
        var renamed = DtoOf(group);
        renamed.Name = "新名字";
        renamed.Code = "NEW-CODE";
        CalculationAffectingFields.For(group, renamed).ShouldBeEmpty();

        var ladder = DtoOf(group);
        ladder.LateAbsenceGraceMinutes = 30;
        CalculationAffectingFields.For(group, ladder).ShouldContain("AbsenceLadder");

        var pattern = DtoOf(group);
        pattern.WorkPattern.RestDays = new List<DayOfWeek> { DayOfWeek.Sunday };
        CalculationAffectingFields.For(group, pattern).ShouldContain("WorkPattern");

        var overtime = DtoOf(group);
        overtime.OvertimeEnabled = true;
        CalculationAffectingFields.For(group, overtime).ShouldContain("OvertimeEnabled");

        var rounding = DtoOf(group);
        rounding.OvertimeRules[0].RoundingMode = RoundingMode.Nearest;
        CalculationAffectingFields.For(group, rounding).ShouldContain("OvertimeRules");

        var minimum = DtoOf(group);
        minimum.OvertimeRules[0].MinimumMinutes = 30;
        CalculationAffectingFields.For(group, minimum).ShouldContain("OvertimeRules");

        var tolerance = DtoOf(group);
        tolerance.OvertimeRules[0].RoundingToleranceMinutes = 5;
        CalculationAffectingFields.For(group, tolerance).ShouldContain("OvertimeRules");
    }

    [Fact]
    public void Shift_Changes_Affect_Calculation_Only_When_A_Calculation_Field_Changed()
    {
        var shift = SampleFixedShift();
        CalculationAffectingFields.For(shift, DtoOf(shift)).ShouldBeEmpty();

        var breaks = DtoOf(shift);
        breaks.RestBreaks.Add(new ShiftRestBreakDto { Start = TimeSpan.FromHours(10), End = TimeSpan.FromMinutes(610) });
        CalculationAffectingFields.For(shift, breaks).ShouldContain("RestBreaks");

        var dto = DtoOf(shift);
        dto.Segments[0].Start = dto.Segments[0].Start.Add(TimeSpan.FromMinutes(30));
        CalculationAffectingFields.For(shift, dto).ShouldContain("Segments");

        var overtime = DtoOf(shift);
        overtime.OvertimeStartTime = TimeSpan.FromHours(18);
        CalculationAffectingFields.For(shift, overtime).ShouldContain("OvertimeStartTime");
    }

    private static AttendanceGroup SampleGroup()
    {
        var shiftId = Guid.NewGuid();
        var pattern = WorkPattern.Weekly(shiftId, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
        var rules = new List<OvertimeRule>
        {
            new(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, 240),
            new(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, 480),
            new(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, 480)
        };
        var group = new AttendanceGroup(Guid.NewGuid(), null, "GRP-1", "考勤组一", pattern, rules,
            makeupDeadlineHours: 48, generateIssues: true, holidayCalendarCode: "CAL-CN");
        group.SetAbsenceLadder(10, 15, 10, 15);
        group.SetMonthlyOvertimeCap(2400);
        group.SetSettlementMode(SettlementMode.Manual);
        return group;
    }

    private static Shift SampleFixedShift()
    {
        var segments = new List<CheckInSegment>
        {
            new(0, TimeSpan.FromHours(9), TimeSpan.FromHours(12)),
            new(1, TimeSpan.FromHours(13), TimeSpan.FromHours(18))
        };
        return Shift.CreateFixed(Guid.NewGuid(), null, "SHF-1", "标准班", segments,
            lateToleranceMinutes: 10, earlyLeaveToleranceMinutes: 10,
            lunchStart: TimeSpan.FromHours(12), lunchEnd: TimeSpan.FromHours(13),
            punchWindowStart: TimeSpan.FromHours(8), punchWindowEnd: TimeSpan.FromHours(19));
    }

    private static CreateUpdateAttendanceGroupDto DtoOf(AttendanceGroup group)
    {
        var pattern = group.WorkPattern;
        return new CreateUpdateAttendanceGroupDto
        {
            Code = group.Code,
            Name = group.Name,
            WorkPattern = new WorkPatternDto
            {
                Type = pattern.Type,
                ShiftId = pattern.ShiftId,
                RestDays = pattern.RestDays.ToList(),
                AltRestDays = pattern.AltRestDays.ToList(),
                Sequence = pattern.Sequence.ToList(),
                AnchorDate = pattern.AnchorDate,
                RotationWeeks = pattern.RotationWeeks
            },
            HolidayCalendarCode = group.HolidayCalendarCode,
            MonthlyOvertimeCapMinutes = group.MonthlyOvertimeCapMinutes,
            MakeupDeadlineHours = group.MakeupDeadlineHours,
            GenerateIssues = group.GenerateIssues,
            SettlementMode = group.SettlementMode,
            OvertimeEnabled = group.OvertimeEnabled,
            LateAbsenceGraceMinutes = group.LateAbsenceGraceMinutes,
            LateAbsenceStepMinutes = group.LateAbsenceStepMinutes,
            EarlyLeaveAbsenceGraceMinutes = group.EarlyLeaveAbsenceGraceMinutes,
            EarlyLeaveAbsenceStepMinutes = group.EarlyLeaveAbsenceStepMinutes,
            OvertimeRules = group.OvertimeRules.Select(r => new OvertimeRuleDto
            {
                Category = r.Category,
                Compensation = r.Compensation,
                Multiplier = r.Multiplier,
                RoundingMinutes = r.RoundingMinutes,
                RoundingMode = r.RoundingMode,
                DailyCapMinutes = r.DailyCapMinutes
            }).ToList()
        };
    }

    private static CreateUpdateShiftDto DtoOf(Shift shift)
    {
        return new CreateUpdateShiftDto
        {
            Code = shift.Code,
            Name = shift.Name,
            Type = shift.Type,
            LateToleranceMinutes = shift.LateToleranceMinutes,
            EarlyLeaveToleranceMinutes = shift.EarlyLeaveToleranceMinutes,
            Segments = shift.Segments.Select(s => new CheckInSegmentDto { Index = s.Index, Start = s.Start, End = s.End }).ToList(),
            RequiredPunchCount = shift.RequiredPunchCount,
            FlexInStart = shift.FlexInStart,
            FlexInEnd = shift.FlexInEnd,
            WorkDurationMinutes = shift.WorkDurationMinutes,
            LunchStart = shift.LunchStart,
            LunchEnd = shift.LunchEnd,
            OvertimeStartTime = shift.OvertimeStartTime,
            PunchWindowStart = shift.PunchWindowStart,
            PunchWindowEnd = shift.PunchWindowEnd
        };
    }
}
