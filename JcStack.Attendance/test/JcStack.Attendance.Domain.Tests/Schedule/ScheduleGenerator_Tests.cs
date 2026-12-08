using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleGenerator_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly Shift Day = Shift.CreateFixed(Guid.NewGuid(), null, "DAY", "白班", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
    private static readonly Shift Night = Shift.CreateFixed(Guid.NewGuid(), null, "NIGHT", "夜班", new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(24)), new CheckInSegment(1, TimeSpan.FromHours(28), TimeSpan.FromHours(32)) }, 0, 0);
    private static WorkPattern MonToFri => WorkPattern.Weekly(Day.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday });
    private static WorkPattern Rotation => WorkPattern.Rotation(new[] { Day.Id, Night.Id }, new[] { DayOfWeek.Sunday }, 2, new DateOnly(2026, 6, 1));
    private static OvertimeRule[] Rules => new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null) };

    private static AttendanceGroup Group(WorkPattern p, string? calendarCode = null)
    { var g = new AttendanceGroup(Guid.NewGuid(), null, "G" + Guid.NewGuid().ToString("N")[..6], "组", p, Rules); g.SetHolidayCalendarCode(calendarCode); return g; }

    private static AttendanceGroup Group(string code) => new(Guid.NewGuid(), null, code, code, MonToFri, Rules);

    private static ScheduleInput Input(DateOnly date, AttendanceGroup group, HolidayCalendar? defaultCal = null, IEnumerable<ScheduleOverride>? empOv = null, IEnumerable<ScheduleOverride>? grpOv = null, Guid? defaultGroupId = null, bool assigned = true, HolidayCalendar? namedCal = null, DateOnly? anchorOverride = null)
    {
        var assignments = assigned ? new[] { new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null, anchorOverride) } : Array.Empty<EmployeeAssignment>();
        var cals = new Dictionary<string, HolidayCalendar>();
        if (namedCal != null) cals[namedCal.Code] = namedCal;
        return new ScheduleInput(Emp, date, assignments, defaultGroupId, (empOv ?? Array.Empty<ScheduleOverride>()).ToList(), (grpOv ?? Array.Empty<ScheduleOverride>()).ToList(),
            new Dictionary<Guid, AttendanceGroup> { [group.Id] = group }, new Dictionary<Guid, Shift> { [Day.Id] = Day, [Night.Id] = Night }, cals, defaultCal, Tz, 4);
    }

    private static HolidayCalendar Cal2026(params (DateOnly, HolidayEntryType)[] entries) => Cal2026("DEFAULT", entries);

    private static HolidayCalendar Cal2026(string code, params (DateOnly, HolidayEntryType)[] entries)
    { var c = new HolidayCalendar(Guid.NewGuid(), null, code, 2026, "2026"); c.ReplaceEntries(entries.Select(e => (e.Item1, e.Item2, (string?)null, HolidayEntrySource.Manual))); return c; }

    [Fact] public void Group_Day_Kind_Agrees_With_The_Resolved_Schedule_For_Every_Day_Of_A_Month()
    {
        // 不在职的日子用 GroupDayKind 推「本该是什么日」，它与 Resolve 的先后规则必须一致：组例外排班 > 日历 > 工作模式
        var group = Group(WorkPattern.AlternatingWeekly(Day.Id, new[] { DayOfWeek.Sunday }, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, new DateOnly(2026, 9, 28)));
        var calendar = Cal2026((new DateOnly(2026, 10, 1), HolidayEntryType.Public), (new DateOnly(2026, 10, 2), HolidayEntryType.Public), (new DateOnly(2026, 10, 5), HolidayEntryType.RestCompensation),
            (new DateOnly(2026, 10, 10), HolidayEntryType.WorkdayCompensation), (new DateOnly(2026, 10, 20), HolidayEntryType.Company));
        var overrides = new[]
        {
            new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, group.Id, new DateOnly(2026, 10, 2), ScheduleOverrideKind.ScheduledWorkday, null, null),
            new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, group.Id, new DateOnly(2026, 10, 14), ScheduleOverrideKind.RestDay, null, null)
        };

        for (var date = new DateOnly(2026, 10, 1); date <= new DateOnly(2026, 10, 31); date = date.AddDays(1))
            ScheduleGenerator.GroupDayKind(group, null, date, overrides, calendar)
                .ShouldBe(ScheduleGenerator.Resolve(Input(date, group, calendar, grpOv: overrides))!.Kind, date.ToString());
    }

    [Fact] public void Weekly_Workdays_Get_The_Shift_Window_And_Rest_Days_The_Natural_Day()
    {
        var d = ScheduleGenerator.Resolve(Input(new DateOnly(2026, 5, 4), Group(MonToFri)))!;
        d.Kind.ShouldBe(DayKind.ScheduledWorkday); d.ShiftId.ShouldBe(Day.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);
        d.WindowStartUtc.ShouldBe(new DateTime(2026, 5, 3, 20, 0, 0, DateTimeKind.Utc));   // 08:00 CST − 4h = 04:00 CST = 前一日 20:00 UTC
        d.WindowEndUtc.ShouldBe(new DateTime(2026, 5, 4, 13, 30, 0, DateTimeKind.Utc));    // 17:30 CST + 4h = 21:30 CST = 13:30 UTC

        var rest = ScheduleGenerator.Resolve(Input(new DateOnly(2026, 5, 2), Group(MonToFri)))!;
        rest.Kind.ShouldBe(DayKind.RestDay); rest.ShiftId.ShouldBeNull();
        rest.WindowStartUtc.ShouldBe(new DateTime(2026, 5, 1, 16, 0, 0, DateTimeKind.Utc)); rest.WindowEndUtc.ShouldBe(new DateTime(2026, 5, 2, 16, 0, 0, DateTimeKind.Utc));
    }

    [Fact] public void Shift_Punch_Window_Overrides_The_Tenant_Tolerance()
    {
        var windowed = Shift.CreateFixed(Guid.NewGuid(), null, "DAY-W", "白班", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
        windowed.SetPunchWindow(TimeSpan.FromHours(7), TimeSpan.FromHours(23.5));
        var group = Group(WorkPattern.Weekly(windowed.Id, new[] { DayOfWeek.Sunday }));
        var input = new ScheduleInput(Emp, new DateOnly(2026, 5, 4),
            new[] { new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null, null) },
            null, new List<ScheduleOverride>(), new List<ScheduleOverride>(),
            new Dictionary<Guid, AttendanceGroup> { [group.Id] = group }, new Dictionary<Guid, Shift> { [windowed.Id] = windowed },
            new Dictionary<string, HolidayCalendar>(), null, Tz, 4);

        var d = ScheduleGenerator.Resolve(input)!;
        d.WindowStartUtc.ShouldBe(new DateTime(2026, 5, 3, 23, 0, 0, DateTimeKind.Utc));   // 07:00 CST，不再是容差推出的 04:00
        d.WindowEndUtc.ShouldBe(new DateTime(2026, 5, 4, 15, 30, 0, DateTimeKind.Utc));    // 23:30 CST
    }

    [Fact] public void An_Assignment_Anchor_Shifts_The_Phase_For_That_Employee()
    {
        // 大小周：组基准 2026-03-16（该周休周日），分配基准往后挪一周 → 同一天相位翻转
        var alternating = Group(WorkPattern.AlternatingWeekly(Day.Id, new[] { DayOfWeek.Sunday }, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, new DateOnly(2026, 3, 16)));
        var saturday = new DateOnly(2026, 3, 21);
        ScheduleGenerator.Resolve(Input(saturday, alternating))!.Kind.ShouldBe(DayKind.ScheduledWorkday);
        ScheduleGenerator.Resolve(Input(saturday, alternating, anchorOverride: new DateOnly(2026, 3, 23)))!.Kind.ShouldBe(DayKind.RestDay);

        // 做四休二：组基准 3/16 起第 1 天，分配基准挪到 3/18 → 同一天落在序列的不同格
        var cycle = Group(WorkPattern.Cycle(new Guid?[] { Day.Id, Day.Id, Night.Id, Night.Id, null, null }, new DateOnly(2026, 3, 16)));
        var date = new DateOnly(2026, 3, 18);
        var d = ScheduleGenerator.Resolve(Input(date, cycle))!;
        d.ShiftId.ShouldBe(Night.Id);
        d.WindowEndUtc.ShouldBe(new DateTime(2026, 3, 19, 4, 0, 0, DateTimeKind.Utc));   // 夜班末段 32h = 次日 08:00 CST，+4h 容差 → 19 日 04:00 UTC
        ScheduleGenerator.Resolve(Input(date, cycle, anchorOverride: new DateOnly(2026, 3, 18)))!.ShiftId.ShouldBe(Day.Id);
    }

    [Theory]
    [InlineData(2026, 5, 1, HolidayEntryType.Public, DayKind.PublicHoliday, false)]
    [InlineData(2026, 5, 4, HolidayEntryType.RestCompensation, DayKind.CompensatoryRest, false)]
    [InlineData(2026, 5, 5, HolidayEntryType.Company, DayKind.CompanyHoliday, false)]
    [InlineData(2026, 4, 25, HolidayEntryType.WorkdayCompensation, DayKind.ScheduledWorkday, true)]   // 周六调休上班，沿用模式班次
    public void A_Calendar_Entry_Decides_The_Day_Kind(int year, int month, int day, HolidayEntryType entry, DayKind kind, bool hasShift)
    {
        var date = new DateOnly(year, month, day);
        var d = ScheduleGenerator.Resolve(Input(date, Group(MonToFri), Cal2026((date, entry))))!;
        d.Kind.ShouldBe(kind); d.DecidedBy.ShouldBe(ScheduleDecidedBy.HolidayCalendar);
        d.ShiftId.ShouldBe(hasShift ? Day.Id : null);
    }

    [Fact] public void A_Group_Uses_The_Calendar_It_Is_Bound_To_Or_Else_The_Default_Calendar()
    {
        var mayDay = new DateOnly(2026, 5, 1);
        // 绑定到一本空日历（连续生产）：默认日历里的法定假不适用
        var empty = new HolidayCalendar(Guid.NewGuid(), null, "CONTINUOUS", 2026, "连续生产");
        ScheduleGenerator.Resolve(Input(mayDay, Group(MonToFri, "CONTINUOUS"), Cal2026((mayDay, HolidayEntryType.Public)), namedCal: empty))!.Kind.ShouldBe(DayKind.ScheduledWorkday);

        // 绑定到某个编码：用那本，不用默认日历
        var plant = Cal2026("PLANT", (mayDay, HolidayEntryType.Public));
        var bound = ScheduleGenerator.Resolve(Input(mayDay, Group(MonToFri, "PLANT"), Cal2026("DEFAULT"), namedCal: plant))!;
        bound.Kind.ShouldBe(DayKind.PublicHoliday); bound.DecidedBy.ShouldBe(ScheduleDecidedBy.HolidayCalendar);

        // 未绑定日历且没有默认日历：不认编码碰巧叫 DEFAULT 的那本
        ScheduleGenerator.Resolve(Input(mayDay, Group(MonToFri), defaultCal: null, namedCal: Cal2026((mayDay, HolidayEntryType.Public))))!.Kind.ShouldBe(DayKind.ScheduledWorkday);
    }

    [Fact] public void Group_Override_RestDay_Beats_Pattern_And_Employee_Override_Beats_Group()
    {
        var g = Group(MonToFri);
        var date = new DateOnly(2026, 5, 4);
        var grpOv = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, g.Id, date, ScheduleOverrideKind.RestDay, null, null);
        ScheduleGenerator.Resolve(Input(date, g, grpOv: new[] { grpOv }))!.Kind.ShouldBe(DayKind.RestDay);
        var empOv = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, date, ScheduleOverrideKind.ScheduledWorkday, Night.Id, null);
        var d = ScheduleGenerator.Resolve(Input(date, g, empOv: new[] { empOv }, grpOv: new[] { grpOv }))!;
        d.Kind.ShouldBe(DayKind.ScheduledWorkday); d.ShiftId.ShouldBe(Night.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.EmployeeOverride);
    }

    [Fact] public void A_Paid_Rest_Override_Makes_A_Workday_A_Paid_Rest_Day_Without_A_Shift()
    {
        var g = Group(MonToFri);
        var monday = new DateOnly(2026, 5, 4);
        var paidRest = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, monday, ScheduleOverrideKind.PaidRestDay, Night.Id, null);
        var d = ScheduleGenerator.Resolve(Input(monday, g, empOv: new[] { paidRest }))!;
        d.Kind.ShouldBe(DayKind.PaidRestDay); d.ShiftId.ShouldBeNull(); d.DecidedBy.ShouldBe(ScheduleDecidedBy.EmployeeOverride);
    }

    [Fact] public void An_Employee_Workday_Override_Without_A_Shift_Follows_The_Group_Even_On_A_Pattern_Rest_Day()
    {
        var saturday = new DateOnly(2026, 5, 2);
        var follow = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, saturday, ScheduleOverrideKind.ScheduledWorkday, null, null);
        var d = ScheduleGenerator.Resolve(Input(saturday, Group(MonToFri), empOv: new[] { follow }))!;
        d.Kind.ShouldBe(DayKind.ScheduledWorkday); d.ShiftId.ShouldBe(Day.Id); d.DecidedBy.ShouldBe(ScheduleDecidedBy.EmployeeOverride);
    }

    [Theory]
    [InlineData("2026-10-31", "DAY")]     // 新版本生效前的周六仍随旧版本的班次
    [InlineData("2026-11-07", "NIGHT")]
    public void Following_The_Group_Uses_The_Version_In_Effect_On_That_Day(string date, string expectedShift)
    {
        var g = Group(MonToFri);
        g.ReplaceTimeline(new List<(DateOnly?, AttendanceGroupRules)>
        {
            (null, VersionRules(Day.Id)),
            (new DateOnly(2026, 11, 1), VersionRules(Night.Id))
        });
        var day = DateOnly.Parse(date);
        var follow = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, day, ScheduleOverrideKind.ScheduledWorkday, null, null);

        ScheduleGenerator.Resolve(Input(day, g, empOv: new[] { follow }))!.ShiftId.ShouldBe(expectedShift == "DAY" ? Day.Id : Night.Id);
    }

    [Fact] public void Following_The_Group_Still_Needs_A_Shift_For_A_Cycle_Rest_Day_And_For_A_Group_Override()
    {
        var cycle = Group(WorkPattern.Cycle(new Guid?[] { Day.Id, null }, new DateOnly(2026, 5, 1)));
        var cycleRest = new DateOnly(2026, 5, 2);
        var follow = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, cycleRest, ScheduleOverrideKind.ScheduledWorkday, null, null);
        var ex = Should.Throw<BusinessException>(() => ScheduleGenerator.Resolve(Input(cycleRest, cycle, empOv: new[] { follow })));
        ex.Code.ShouldBe(AttendanceErrorCodes.ScheduleOverrideShiftRequired);
        ex.Data["EmployeeId"].ShouldBe(Emp);   // 定位到具体员工，而不是只有日期

        var weekly = Group(MonToFri);
        var saturday = new DateOnly(2026, 5, 2);
        var groupOverride = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, weekly.Id, saturday, ScheduleOverrideKind.ScheduledWorkday, null, null);
        Should.Throw<BusinessException>(() => ScheduleGenerator.Resolve(Input(saturday, weekly, grpOv: new[] { groupOverride })))
            .Code.ShouldBe(AttendanceErrorCodes.ScheduleOverrideShiftRequired);
    }

    private static AttendanceGroupRules VersionRules(Guid shiftId) => new(
        "组", WorkPattern.Weekly(shiftId, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), null, null,
        true, Rules, null, null, true, SettlementMode.System, null, null, null, null);

    [Fact] public void An_Override_To_A_Workday_Needs_A_Shift_That_Exists()
    {
        var monday = new DateOnly(2026, 5, 4);
        var unknownShift = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, monday, ScheduleOverrideKind.ScheduledWorkday, Guid.NewGuid(), null);
        Should.Throw<BusinessException>(() => ScheduleGenerator.Resolve(Input(monday, Group(MonToFri), empOv: new[] { unknownShift }))).Code.ShouldBe(AttendanceErrorCodes.ShiftNotFound);
    }

    [Fact] public void Unassigned_Employee_Uses_Default_Group_Or_Null()
    {
        var g = Group(MonToFri);
        ScheduleGenerator.Resolve(Input(new DateOnly(2026, 5, 4), g, assigned: false)).ShouldBeNull();
        var d = ScheduleGenerator.Resolve(Input(new DateOnly(2026, 5, 4), g, assigned: false, defaultGroupId: g.Id))!;
        d.AssignmentSource.ShouldBe(AssignmentSource.DefaultGroup);
    }

    [Fact]
    public void A_Deactivated_Group_Still_Governs_Its_Assignments_And_Its_Default_Fallback()
    {
        // 停用只表示不能再往这个组里分配人；已有分配照常管辖，否则停用一个只在历史月份用过的组，
        // 重排会把那几个月的排班行整段删掉。默认组停用后也照样兜底没有分配的人
        var date = new DateOnly(2026, 5, 4);
        var deactivated = Group(MonToFri).SetActive(false);
        var defaultGroup = Group(MonToFri);
        var assignments = new List<EmployeeAssignment>
        {
            new(Guid.NewGuid(), null, Emp, deactivated.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null)
        };
        var groups = new Dictionary<Guid, AttendanceGroup> { [deactivated.Id] = deactivated, [defaultGroup.Id] = defaultGroup };

        var resolved = ScheduleGenerator.ResolveGroup(date, assignments, defaultGroup.Id, groups);
        resolved.ShouldNotBeNull();
        resolved.Value.Group.Id.ShouldBe(deactivated.Id);
        resolved.Value.Source.ShouldBe(AssignmentSource.Manual);

        var fallback = ScheduleGenerator.ResolveGroup(date, Array.Empty<EmployeeAssignment>(), deactivated.Id, groups);
        fallback.ShouldNotBeNull();
        fallback.Value.Source.ShouldBe(AssignmentSource.DefaultGroup);
    }

    [Fact]
    public void Assignment_To_A_Deleted_Group_Yields_To_A_Lower_Priority_Assignment_On_An_Existing_Group()
    {
        // 指向已删除组的 Manual 分配等同于不存在，管辖权落到仍指向现存组的 DepartmentRule 分配上；
        // 若先按优先级选再判组在不在，这天会解析不出组，而地平线窗口仍按整段算，缺口永不收敛
        var date = new DateOnly(2026, 5, 4);
        var deletedGroupId = Guid.NewGuid();
        var departmentGroup = Group(MonToFri);
        var assignments = new List<EmployeeAssignment>
        {
            new(Guid.NewGuid(), null, Emp, deletedGroupId, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null),
            new(Guid.NewGuid(), null, Emp, departmentGroup.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.DepartmentRule, null)
        };
        var groups = new Dictionary<Guid, AttendanceGroup> { [departmentGroup.Id] = departmentGroup };

        var resolved = ScheduleGenerator.ResolveGroup(date, assignments, null, groups);

        resolved.ShouldNotBeNull();
        resolved.Value.Group.Id.ShouldBe(departmentGroup.Id);
        resolved.Value.Source.ShouldBe(AssignmentSource.DepartmentRule);
    }

    // 几种来源的分配可以并存：标签压部门（标签是显式挑出来的人群），花名册压标签，企微规则压花名册（花名册只作兜底），手工压一切
    [Theory]
    [InlineData(AssignmentSource.Manual, AssignmentSource.DepartmentRule, AssignmentSource.TagRule, AssignmentSource.Roster, AssignmentSource.WeComRule, AssignmentSource.Manual)]
    [InlineData(AssignmentSource.WeComRule, AssignmentSource.DepartmentRule, AssignmentSource.TagRule, AssignmentSource.Roster, AssignmentSource.WeComRule)]
    [InlineData(AssignmentSource.Roster, AssignmentSource.DepartmentRule, AssignmentSource.TagRule, AssignmentSource.Roster)]
    [InlineData(AssignmentSource.TagRule, AssignmentSource.DepartmentRule, AssignmentSource.TagRule)]
    [InlineData(AssignmentSource.DepartmentRule, AssignmentSource.DepartmentRule)]
    public void PickBySource_priority(AssignmentSource expected, params AssignmentSource[] present)
    {
        var date = new DateOnly(2026, 5, 4);
        var groups = present.ToDictionary(s => s, s => Group(s.ToString().ToUpperInvariant()));
        var assignments = present.Select(s => new EmployeeAssignment(Guid.NewGuid(), null, Emp, groups[s].Id, new DateOnly(2026, 1, 1), null, s, null)).ToList();

        var resolved = ScheduleGenerator.ResolveGroup(date, assignments, null, groups.Values.ToDictionary(g => g.Id))!.Value;

        resolved.Source.ShouldBe(expected);
        resolved.Group.Id.ShouldBe(groups[expected].Id);
    }

    [Fact] public void A_Workday_Compensation_On_A_Pattern_Rest_Day_Takes_The_Shift_The_Pattern_Implies()
    {
        // 循环：取模式顺序里的第一个班次
        var cycle = Group(WorkPattern.Cycle(new Guid?[] { null, Night.Id, Day.Id }, new DateOnly(2026, 4, 25)));
        var d = ScheduleGenerator.Resolve(Input(new DateOnly(2026, 4, 25), cycle, Cal2026((new DateOnly(2026, 4, 25), HolidayEntryType.WorkdayCompensation))))!;
        d.Kind.ShouldBe(DayKind.ScheduledWorkday); d.ShiftId.ShouldBe(Night.Id);

        // 轮换：落在晚班块里就上晚班
        var rotation = ScheduleGenerator.Resolve(Input(new DateOnly(2026, 6, 21), Group(Rotation), Cal2026((new DateOnly(2026, 6, 21), HolidayEntryType.WorkdayCompensation))))!;
        rotation.Kind.ShouldBe(DayKind.ScheduledWorkday); rotation.ShiftId.ShouldBe(Night.Id); rotation.DecidedBy.ShouldBe(ScheduleDecidedBy.HolidayCalendar);
    }

    // 轮换的班次只由日期与锚点决定，一天的临时调班不会把之后的相位带偏
    [Fact] public void Rotation_One_Day_Override_Does_Not_Shift_The_Following_Days()
    {
        var g = Group(Rotation);
        var friday = new DateOnly(2026, 6, 12);   // 白班块里的周五
        var ov = new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, Emp, friday, ScheduleOverrideKind.ScheduledWorkday, Night.Id, null);

        var fri = ScheduleGenerator.Resolve(Input(friday, g, empOv: new[] { ov }))!;
        var sat = ScheduleGenerator.Resolve(Input(friday.AddDays(1), g, empOv: new[] { ov }))!;
        var nextMon = ScheduleGenerator.Resolve(Input(friday.AddDays(3), g, empOv: new[] { ov }))!;
        fri.ShiftId.ShouldBe(Night.Id); fri.DecidedBy.ShouldBe(ScheduleDecidedBy.EmployeeOverride);
        sat.ShiftId.ShouldBe(Day.Id); sat.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);
        nextMon.ShiftId.ShouldBe(Night.Id); nextMon.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);   // 6/15 本来就换晚班块
    }

    // 周期中途换相位：旧分配收到前一天，新分配带新锚点从当天生效，之前的日子不变
    [Fact] public void Rotation_Phase_Switch_Mid_Block_Applies_From_The_New_Assignments_Effective_Date()
    {
        var g = Group(Rotation);
        var switchDay = new DateOnly(2026, 7, 6);   // 白班块（6/29–7/12）中间的周一
        var assignments = new[]
        {
            new EmployeeAssignment(Guid.NewGuid(), null, Emp, g.Id, new DateOnly(2026, 1, 1), switchDay.AddDays(-1), AssignmentSource.Manual, null),
            new EmployeeAssignment(Guid.NewGuid(), null, Emp, g.Id, switchDay, null, AssignmentSource.Manual, null, new DateOnly(2026, 6, 15))
        };
        ScheduleDecision On(DateOnly date) => ScheduleGenerator.Resolve(new ScheduleInput(Emp, date, assignments, null, Array.Empty<ScheduleOverride>(), Array.Empty<ScheduleOverride>(),
            new Dictionary<Guid, AttendanceGroup> { [g.Id] = g }, new Dictionary<Guid, Shift> { [Day.Id] = Day, [Night.Id] = Night }, new Dictionary<string, HolidayCalendar>(), null, Tz, 4))!;

        On(switchDay.AddDays(-3)).ShiftId.ShouldBe(Day.Id);    // 7/3 仍按甲组
        On(switchDay).ShiftId.ShouldBe(Night.Id);              // 7/6 起按乙组
        On(switchDay.AddDays(7)).ShiftId.ShouldBe(Day.Id);     // 7/13 乙组换白，甲组此时是晚
    }

    [Fact] public void Window_On_The_Dst_Gap_Day_Does_Not_Throw_And_Starts_No_Later_Than_The_Shift()
    {
        // 柏林 2026-03-29 春进：班次起点 02:30 落在被跳过的空隙里，容差前推后的窗口起点同样要落进空隙
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var day = new DateOnly(2026, 3, 29);
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "EARLY", "早班", new[] { new CheckInSegment(0, TimeSpan.FromHours(2.5), TimeSpan.FromHours(6)) }, 0, 0);

        var (windowStart, windowEnd) = ScheduleGenerator.Window(day, shift, berlin, 4);
        var (segStart, _) = ScheduleGenerator.Window(day, shift, berlin, 0);

        windowStart.ShouldBeLessThanOrEqualTo(segStart);
        windowEnd.ShouldBeGreaterThan(windowStart);
    }
}
