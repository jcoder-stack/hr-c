using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Guids;
using Volo.Abp.SettingManagement;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Policy;

public class AttendanceGroupAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IAttendanceGroupAppService _service;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly Schedule.IEmployeeAssignmentAppService _assignmentAppService;
    private readonly Schedule.IAssignmentRuleRepository _ruleRepository;
    private readonly IGuidGenerator _guidGenerator;
    private readonly IAttendanceDayRepository _dayRepository;

    public AttendanceGroupAppService_Tests()
    {
        _service = GetRequiredService<IAttendanceGroupAppService>();
        _groupRepository = GetRequiredService<IAttendanceGroupRepository>();
        _assignmentAppService = GetRequiredService<Schedule.IEmployeeAssignmentAppService>();
        _ruleRepository = GetRequiredService<Schedule.IAssignmentRuleRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
        _dayRepository = GetRequiredService<IAttendanceDayRepository>();
    }

    private async Task<(Guid GroupId, Guid AssignmentId)> SeedGroupWithOpenEndedAssignmentAsync()
    {
        var group = await CreateGroupAsync("AG-INUSE1");
        var assignment = await _assignmentAppService.CreateAsync(new Schedule.CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2020, 1, 1)
        });
        return (group.Id, assignment.Id);
    }

    private async Task<(Guid GroupId, Guid AssignmentId)> SeedGroupWithAssignmentExpiredYesterdayAsync()
    {
        var group = await CreateGroupAsync("AG-INUSE2");
        var yesterday = (await GetTodayAsync()).AddDays(-1);
        var assignment = await _assignmentAppService.CreateAsync(new Schedule.CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2020, 1, 1), ExpiryDate = yesterday
        });
        return (group.Id, assignment.Id);
    }

    private async Task<Guid> SeedGroupTargetedByAnOpenEndedRuleAsync()
    {
        var group = await CreateGroupAsync("AG-RULEINUSE1");
        var rule = Schedule.AssignmentRule.ForDepartment(_guidGenerator.Create(), null, group.Id, AttendanceTestData.DepartmentRootId, false, new DateOnly(2020, 1, 1), null, priority: 0);
        await _ruleRepository.InsertAsync(rule, autoSave: true);
        return group.Id;
    }

    private async Task<Guid> SeedGroupTargetedByARuleExpiredYesterdayAsync()
    {
        var group = await CreateGroupAsync("AG-RULEINUSE2");
        var yesterday = (await GetTodayAsync()).AddDays(-1);
        var rule = Schedule.AssignmentRule.ForDepartment(_guidGenerator.Create(), null, group.Id, AttendanceTestData.DepartmentRootId, false, new DateOnly(2020, 1, 1), yesterday, priority: 0);
        await _ruleRepository.InsertAsync(rule, autoSave: true);
        return group.Id;
    }

    [Fact]
    public async Task Delete_And_Deactivate_Are_Refused_While_A_Current_Or_Future_Assignment_Still_Points_At_The_Group()
    {
        // 组一删，指向它的分配解析不出组，那些人从此不再生成排班且没有任何提示——宁可拒绝
        var (groupId, _) = await SeedGroupWithOpenEndedAssignmentAsync();

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(groupId));
        ex.Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupDeleteInUse);
        ex.Data["AssignmentCount"].ShouldBe(1);
        (await Should.ThrowAsync<BusinessException>(() => _service.DeactivateAsync(groupId))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInUse);
    }

    [Fact]
    public async Task An_Ended_Assignment_In_An_Open_Period_Blocks_Delete_But_Not_Deactivate()
    {
        // 未封账的日子还会重算，组删了就找不到；停用的组还在库里，照样找得到
        var (groupId, _) = await SeedGroupWithAssignmentExpiredYesterdayAsync();

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(groupId));
        ex.Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupDeleteInUse);
        ex.Data["AssignmentCount"].ShouldBe(1);

        (await _service.DeactivateAsync(groupId)).IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task Delete_Succeeds_When_Every_Assignment_And_Rule_Ended_Inside_Closed_Periods()
    {
        // 分配横跨两个相邻的已封周期，哪一个单独都装不下它，合起来才整段已封
        var (assignedGroupId, _) = await SeedGroupWithAssignmentExpiredYesterdayAsync();
        var ruledGroupId = await SeedGroupTargetedByARuleExpiredYesterdayAsync();
        await CloseHistoryUpToYesterdayAsync();

        await _service.DeleteAsync(assignedGroupId);
        await _service.DeleteAsync(ruledGroupId);

        (await _groupRepository.FindAsync(assignedGroupId)).ShouldBeNull();
        (await _groupRepository.FindAsync(ruledGroupId)).ShouldBeNull();
    }

    [Fact]
    public async Task A_Group_Schedule_Override_From_Today_Blocks_Delete()
    {
        var group = await CreateGroupAsync("AG-OVERRIDE");
        await WithUnitOfWorkAsync(async () => await GetRequiredService<Schedule.IScheduleOverrideRepository>().InsertAsync(
            new Schedule.ScheduleOverride(_guidGenerator.Create(), null, Schedule.ScheduleOverrideScope.AttendanceGroup, group.Id, await GetTodayAsync(), Schedule.ScheduleOverrideKind.RestDay, null, null)));

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(group.Id));

        ex.Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupDeleteInUse);
        ex.Data["OverrideCount"].ShouldBe(1);
    }

    private async Task<Guid> SeedGroupMappedFromARuleNameAsync(string code, DateOnly? effectiveTo)
    {
        var group = await CreateGroupAsync(code);
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(
            new RuleGroupMapping(_guidGenerator.Create(), null, code + "规则", group.Id, new DateOnly(2020, 1, 1), effectiveTo)));
        return group.Id;
    }

    [Fact]
    public async Task Delete_Is_Refused_While_A_Rule_Mapping_Still_Points_At_The_Group_Outside_Closed_History()
    {
        // 登记还在，下次导入或重建会给人生成指向已删组的企微规则分配，这些人从此排不出班
        var mapped = await SeedGroupMappedFromARuleNameAsync("AG-MAPPED1", null);
        var mappedUntilYesterday = await SeedGroupMappedFromARuleNameAsync("AG-MAPPED2", (await GetTodayAsync()).AddDays(-1));
        await CloseHistoryUpToYesterdayAsync();

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(mapped));
        ex.Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupDeleteInUse);
        ex.Data["MappingCount"].ShouldBe(1);

        await _service.DeleteAsync(mappedUntilYesterday);
        (await _groupRepository.FindAsync(mappedUntilYesterday)).ShouldBeNull();
    }

    private async Task CloseHistoryUpToYesterdayAsync()
    {
        var today = await GetTodayAsync();
        var periods = GetRequiredService<Settlement.IAttendancePeriodRepository>();
        foreach (var (code, from, to) in new[] { ("2020-01", new DateOnly(2020, 1, 1), today.AddDays(-31)), ("2025-12", today.AddDays(-30), today.AddDays(-1)) })
        {
            var period = new Settlement.AttendancePeriod(_guidGenerator.Create(), null, code, from, to);
            period.Close(null, DateTime.UtcNow, 480);
            await WithUnitOfWorkAsync(() => periods.InsertAsync(period));
        }
    }

    [Fact]
    public async Task Deactivate_Is_Refused_While_A_Rule_Targets_The_Group_Or_It_Is_The_Tenant_Default()
    {
        // 规则每次展开都会重新把人分进这个组，只数分配拦不住它
        var ruled = await SeedGroupTargetedByAnOpenEndedRuleAsync();
        (await Should.ThrowAsync<BusinessException>(() => _service.DeactivateAsync(ruled))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInUse);

        // 默认组不以分配或规则的形式存在，却一直在给没有分配的在职员工出排班
        var fallback = await CreateGroupAsync("AG-DEFAULT");
        await GetRequiredService<ISettingManager>().SetGlobalAsync(Settings.AttendanceSettings.DefaultAttendanceGroupId, fallback.Id.ToString());
        (await Should.ThrowAsync<BusinessException>(() => _service.DeactivateAsync(fallback.Id))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInUse);
    }

    [Fact]
    public async Task Should_Throw_When_Pattern_References_Unknown_Shift()
    {
        var ex = await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "X",
            Name = "X",
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = Guid.NewGuid(), RestDays = { DayOfWeek.Sunday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1 },
                new() { Category = DayKindCategory.RestDay, Multiplier = 1 },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1 }
            }
        }));
        ex.Code.ShouldBe(AttendanceErrorCodes.ShiftNotFound);
    }

    [Fact]
    public async Task Should_Reject_Incomplete_Cycle_And_Rotation_Patterns()
    {
        var (dayId, nightId) = await CreateDayAndNightShiftsAsync("BAD");
        var cycle = GroupDto("AG-CYC", new WorkPatternDto { Type = WorkPatternType.Cycle, Sequence = { dayId, dayId, null, null } });
        (await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(cycle))).Code.ShouldBe(AttendanceErrorCodes.WorkPatternInvalid);

        var noWeeks = GroupDto("AG-ROT2", RotationPattern(dayId, nightId));
        noWeeks.WorkPattern.RotationWeeks = null;
        var ex = await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(noWeeks));
        ex.Code.ShouldBe(AttendanceErrorCodes.WorkPatternInvalid);
        ex.Data["Reason"].ShouldBe("RotationWeeksRequired");

        var nullEntry = GroupDto("AG-ROT4", RotationPattern(dayId, nightId));
        nullEntry.WorkPattern.Sequence = new List<Guid?> { dayId, null, nightId };
        ex = await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(nullEntry));
        ex.Data["Reason"].ShouldBe("RotationShiftsInvalid");
    }

    [Fact]
    public async Task Should_Leave_The_Absence_Ladder_Unset_And_Reject_Invalid_Step()
    {
        // 判罚阶梯是业务参数，没人配就等于没有这条规则——迟到早退照实记录，不折成旷工
        var created = await CreateGroupAsync("AG-LADDER");
        created.LateAbsenceGraceMinutes.ShouldBeNull();
        created.LateAbsenceStepMinutes.ShouldBeNull();
        created.EarlyLeaveAbsenceGraceMinutes.ShouldBeNull();
        created.EarlyLeaveAbsenceStepMinutes.ShouldBeNull();

        var input = ToUpdateDto(created);
        input.LateAbsenceGraceMinutes = 45; input.LateAbsenceStepMinutes = 30; input.EarlyLeaveAbsenceGraceMinutes = null; input.EarlyLeaveAbsenceStepMinutes = null;
        var updated = await _service.UpdateAsync(created.Id, input);
        updated.LateAbsenceGraceMinutes.ShouldBe(45); updated.LateAbsenceStepMinutes.ShouldBe(30); updated.EarlyLeaveAbsenceGraceMinutes.ShouldBeNull();

        input.LateAbsenceStepMinutes = 0;
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(created.Id, input))).Code.ShouldBe(AttendanceErrorCodes.AbsenceThresholdInvalid);
    }

    [Fact]
    public async Task Should_Keep_Manual_Settlement_Mode_When_Update_Dto_Omits_It()
    {
        // 前端未跟进新字段时整批回写不带 SettlementMode，不能把人工核算组悄悄改回 System
        var created = await CreateGroupAsync("AG-SETTLEMODE");
        var manual = await _service.UpdateAsync(created.Id, WithSettlementMode(ToUpdateDto(created), SettlementMode.Manual));
        manual.SettlementMode.ShouldBe(SettlementMode.Manual);

        var input = ToUpdateDto(created);
        input.SettlementMode.ShouldBeNull();
        var updated = await _service.UpdateAsync(created.Id, input);

        updated.SettlementMode.ShouldBe(SettlementMode.Manual);
    }

    private static CreateUpdateAttendanceGroupDto WithSettlementMode(CreateUpdateAttendanceGroupDto dto, SettlementMode mode) { dto.SettlementMode = mode; return dto; }

    [Fact]
    public async Task Creating_A_Group_Does_Not_Enqueue_Regenerate()
    {
        // 新建的考勤组还没有人被分配进来，重排全员没有意义
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await CreateGroupAsync("AG-NEW1");

        capture.Captured.ShouldBeEmpty();
    }

    [Fact]
    public async Task Should_Not_Enqueue_Regenerate_When_Only_Name_Changes()
    {
        var created = await CreateGroupAsync("AG-RENAME");

        var input = ToUpdateDto(created);
        input.Name = "改了个名字";

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await _service.UpdateAsync(created.Id, input);

        // WorkPattern 与 HolidayCalendarCode 都没变，不应该入队重排几百人的排班
        capture.Captured.ShouldBeEmpty();
    }

    [Fact]
    public async Task Holiday_Calendar_Reference_Is_Accepted_When_The_Code_Only_Exists_For_Another_Year()
    {
        // 年底先建好下一年日历再建组是常态，不能因为当前年份没有同编码日历就拒绝
        var otherYear = (await GetTodayAsync()).Year + 1;
        await GetRequiredService<IHolidayCalendarRepository>().InsertAsync(new HolidayCalendar(_guidGenerator.Create(), null, "NEXT-ONLY", otherYear, "下一年"), autoSave: true);

        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "AG-NEXT-ST", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await _service.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "AG-NEXT", Name = "AG-NEXT", HolidayCalendarCode = "NEXT-ONLY",
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 1m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m }
            }
        });

        group.HolidayCalendarCode.ShouldBe("NEXT-ONLY");
        var ex = await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(group.Id, WithCalendar(ToUpdateDto(group), "NOWHERE")));
        ex.Code.ShouldBe(AttendanceErrorCodes.HolidayCalendarNotFound);
    }

    private async Task<(Guid DayId, Guid NightId)> CreateDayAndNightShiftsAsync(string prefix)
    {
        var shifts = GetRequiredService<IShiftAppService>();
        var day = await shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = prefix + "-DAY", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var night = await shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = prefix + "-NIGHT", Name = "晚班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(20), End = TimeSpan.FromHours(23.5) } }
        });
        return (day.Id, night.Id);
    }

    private static WorkPatternDto RotationPattern(Guid dayId, Guid nightId, int weeks = 2)
        => new() { Type = WorkPatternType.Rotation, Sequence = { dayId, nightId }, RestDays = { DayOfWeek.Sunday }, RotationWeeks = weeks, AnchorDate = new DateOnly(2026, 6, 1) };

    private static CreateUpdateAttendanceGroupDto GroupDto(string code, WorkPatternDto pattern) => new()
    {
        Code = code, Name = code, WorkPattern = pattern,
        OvertimeRules =
        {
            new() { Category = DayKindCategory.Workday, Multiplier = 1m },
            new() { Category = DayKindCategory.RestDay, Multiplier = 1m },
            new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m }
        }
    };

    [Fact]
    public async Task Should_Create_A_Rotation_Group_And_Read_Its_Rotation_Weeks_Back()
    {
        var (dayId, nightId) = await CreateDayAndNightShiftsAsync("ROT1");
        var created = await _service.CreateAsync(GroupDto("AG-ROT1", RotationPattern(dayId, nightId)));

        var fetched = await _service.GetAsync(created.Id);
        fetched.WorkPattern.Type.ShouldBe(WorkPatternType.Rotation);
        fetched.WorkPattern.RotationWeeks.ShouldBe(2);
        fetched.WorkPattern.Sequence.ShouldBe(new Guid?[] { dayId, nightId });
        fetched.WorkPattern.AnchorDate.ShouldBe(new DateOnly(2026, 6, 1));
        fetched.WorkPattern.ShiftId.ShouldBeNull();
        fetched.OvertimeRules.Count.ShouldBe(3);
    }

    /// <summary>同类型内改 N 或改锚点，分配上的相位覆盖仍然有意义，不能像换模式那样清掉。</summary>
    [Fact]
    public async Task Should_Keep_Assignment_Anchors_When_Only_The_Rotation_Weeks_Change()
    {
        var (dayId, nightId) = await CreateDayAndNightShiftsAsync("ROT3");
        var group = await _service.CreateAsync(GroupDto("AG-ROT3", RotationPattern(dayId, nightId)));
        var assignmentAppService = GetRequiredService<Schedule.IEmployeeAssignmentAppService>();
        var assignment = await assignmentAppService.CreateAsync(new Schedule.CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 6, 1), AnchorDate = new DateOnly(2026, 6, 15)
        });

        var updateDto = ToUpdateDto(group);
        updateDto.WorkPattern = RotationPattern(dayId, nightId, weeks: 3);
        await _service.UpdateAsync(group.Id, updateDto);
        (await assignmentAppService.GetAsync(assignment.Id)).AnchorDate.ShouldBe(new DateOnly(2026, 6, 15));

        updateDto.WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = dayId, RestDays = { DayOfWeek.Sunday } };
        await _service.UpdateAsync(group.Id, updateDto);
        (await assignmentAppService.GetAsync(assignment.Id)).AnchorDate.ShouldBeNull();
    }

    /// <summary>分配上的基准日只有一份，今天在用的版本换了模式才清；未来版本换模式时今天的版本还要用它。</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Assignment_Anchors_Are_Cleared_Only_When_Todays_Pattern_Type_Changes(bool fromNextMonth, bool cleared)
    {
        var (dayId, nightId) = await CreateDayAndNightShiftsAsync(fromNextMonth ? "ROT4" : "ROT5");
        var group = await _service.CreateAsync(GroupDto(fromNextMonth ? "AG-ROT4" : "AG-ROT5", RotationPattern(dayId, nightId)));
        var assignmentAppService = GetRequiredService<Schedule.IEmployeeAssignmentAppService>();
        var assignment = await assignmentAppService.CreateAsync(new Schedule.CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 6, 1), AnchorDate = new DateOnly(2026, 6, 15)
        });

        var updateDto = ToUpdateDto(group);
        updateDto.WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = dayId, RestDays = { DayOfWeek.Sunday } };
        updateDto.EffectiveFrom = fromNextMonth ? (await GetTodayAsync()).AddMonths(1) : null;
        await _service.UpdateAsync(group.Id, updateDto);

        (await assignmentAppService.GetAsync(assignment.Id)).AnchorDate.ShouldBe(cleared ? null : new DateOnly(2026, 6, 15));
    }

    [Fact]
    public async Task List_And_Detail_Show_Todays_Version_While_A_Later_One_Waits_To_Take_Effect()
    {
        var group = await CreateGroupAsync("AG-FUTURE");
        var updateDto = ToUpdateDto(group);
        updateDto.Name = "下月改名后";
        updateDto.EffectiveFrom = (await GetTodayAsync()).AddMonths(1);
        await _service.UpdateAsync(group.Id, updateDto);

        (await _service.GetAsync(group.Id)).Name.ShouldBe(group.Name);
        var byTodaysName = await _service.GetListAsync(new GetAttendanceGroupListInput { Filter = group.Name });
        byTodaysName.Items.ShouldContain(g => g.Id == group.Id && g.Name == group.Name);
        (await _service.GetListAsync(new GetAttendanceGroupListInput { Filter = "下月改名后" })).Items.ShouldNotContain(g => g.Id == group.Id);
    }

    private static CreateUpdateAttendanceGroupDto WithCalendar(CreateUpdateAttendanceGroupDto dto, string? code) { dto.HolidayCalendarCode = code; return dto; }

    [Fact]
    public async Task Enabling_Overtime_Rejects_Shift_Without_Start_Time()
    {
        var group = await CreateGroupAsync("AG-OT1");
        var shiftId = group.WorkPattern.ShiftId!.Value;
        var input = ToUpdateDto(group);
        input.OvertimeEnabled = true;

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(group.Id, input));
        ex.Code.ShouldBe(AttendanceErrorCodes.OvertimeStartTimeMissing);

        var shiftService = GetRequiredService<IShiftAppService>();
        var shift = await shiftService.GetAsync(shiftId);
        await shiftService.UpdateAsync(shiftId, new CreateUpdateShiftDto
        {
            Code = shift.Code, Name = shift.Name, Type = shift.Type,
            Segments = shift.Segments.Select(x => new CheckInSegmentDto { Index = x.Index, Start = x.Start, End = x.End }).ToList(),
            LunchStart = shift.LunchStart, LunchEnd = shift.LunchEnd,
            OvertimeStartTime = TimeSpan.FromHours(18)
        });

        var saved = await _service.UpdateAsync(group.Id, input);
        saved.OvertimeEnabled.ShouldBeTrue();
        (await _service.GetAsync(group.Id)).OvertimeEnabled.ShouldBeTrue();
    }

    private async Task<(AttendanceGroupDto Group, CreateUpdateShiftDto ShiftInput, Guid ShiftId)> CreateOvertimeEnabledGroupAsync(string code)
    {
        var group = await CreateGroupAsync(code);
        var shiftId = group.WorkPattern.ShiftId!.Value;
        var shifts = GetRequiredService<IShiftAppService>();
        var shift = await shifts.GetAsync(shiftId);
        var shiftInput = new CreateUpdateShiftDto
        {
            Code = shift.Code, Name = shift.Name, Type = shift.Type,
            Segments = shift.Segments.Select(x => new CheckInSegmentDto { Index = x.Index, Start = x.Start, End = x.End }).ToList(),
            LunchStart = shift.LunchStart, LunchEnd = shift.LunchEnd,
            OvertimeStartTime = TimeSpan.FromHours(18)
        };
        await shifts.UpdateAsync(shiftId, shiftInput);
        var input = ToUpdateDto(group);
        input.OvertimeEnabled = true;
        return (await _service.UpdateAsync(group.Id, input), shiftInput, shiftId);
    }

    [Fact]
    public async Task Turning_Overtime_Off_And_Clearing_Rules_In_One_Save_Succeeds()
    {
        var (group, _, _) = await CreateOvertimeEnabledGroupAsync("AG-OT2");
        var input = ToUpdateDto(group);
        input.OvertimeEnabled = false;
        input.OvertimeRules = new List<OvertimeRuleDto>();

        var saved = await _service.UpdateAsync(group.Id, input);

        saved.OvertimeEnabled.ShouldBeFalse();
        saved.OvertimeRules.ShouldBeEmpty();
    }

    [Fact]
    public async Task Clearing_Start_Time_Of_A_Shift_Used_By_An_Overtime_Group_Is_Refused()
    {
        var (_, shiftInput, shiftId) = await CreateOvertimeEnabledGroupAsync("AG-OT3");
        shiftInput.OvertimeStartTime = null;

        var ex = await Should.ThrowAsync<BusinessException>(() => GetRequiredService<IShiftAppService>().UpdateAsync(shiftId, shiftInput));

        ex.Code.ShouldBe(AttendanceErrorCodes.OvertimeStartTimeMissing);
        ex.Data["ShiftCode"].ShouldBe(shiftInput.Code);
    }

    private async Task<AttendanceGroupDto> CreateGroupAsync(string code)
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = code + "-ST",
            Name = "白班",
            Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        return await _service.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = code,
            Name = code,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 1m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m }
            }
        });
    }

    private static CreateUpdateAttendanceGroupDto ToUpdateDto(AttendanceGroupDto dto) => new()
    {
        Code = dto.Code,
        Name = dto.Name,
        WorkPattern = dto.WorkPattern,
        HolidayCalendarCode = dto.HolidayCalendarCode,
        MonthlyOvertimeCapMinutes = dto.MonthlyOvertimeCapMinutes,
        MakeupDeadlineHours = dto.MakeupDeadlineHours,
        GenerateIssues = dto.GenerateIssues,
        OvertimeRules = dto.OvertimeRules,
        LateAbsenceGraceMinutes = dto.LateAbsenceGraceMinutes,
        LateAbsenceStepMinutes = dto.LateAbsenceStepMinutes,
        EarlyLeaveAbsenceGraceMinutes = dto.EarlyLeaveAbsenceGraceMinutes,
        EarlyLeaveAbsenceStepMinutes = dto.EarlyLeaveAbsenceStepMinutes
    };

    [Fact]
    public async Task Update_Impact_Counts_Calculated_Days_When_The_Ladder_Changed()
    {
        var group = await CreateGroupAsync("AG-IMPACT2");
        await SeedCalculatedDaysAsync(group.Id, AttendanceTestData.EmployeeAId, new DateOnly(2026, 6, 1), 3);
        var input = ToUpdateInput(group);
        input.LateAbsenceGraceMinutes = 30;

        var impact = await _service.GetUpdateImpactAsync(group.Id, input);

        impact.ChangedFields.ShouldContain("AbsenceLadder");
        impact.Days.ShouldBe(3);
        impact.Employees.ShouldBe(1);
        impact.From.ShouldBe(new DateOnly(2026, 6, 1));
    }

    [Fact]
    public async Task Saving_Recalculates_Only_With_The_Flag_And_Then_Enqueues_One_Run_Per_Period()
    {
        // 日结果横跨 6 月与 7 月两个结算周期（默认周期起始日为每月 1 号）
        var group = await CreateGroupAsync("AG-RECALC");
        await SeedCalculatedDaysAsync(group.Id, AttendanceTestData.EmployeeAId, new DateOnly(2026, 6, 29), 4);
        var runs = GetRequiredService<IRecalculationRunRepository>();
        var input = ToUpdateInput(group);
        input.LateAbsenceGraceMinutes = 30;
        input.LateAbsenceStepMinutes = 30;

        // RecalculateAfterSave 不传即默认 false：HR 没点确认，保存就只是保存
        await _service.UpdateAsync(group.Id, input);
        (await runs.GetPagedListAsync(0, 10)).ShouldBeEmpty();

        input.LateAbsenceGraceMinutes = 45;
        input.RecalculateAfterSave = true;
        var updated = await _service.UpdateAsync(group.Id, input);

        updated.RecalculationSkipped.ShouldBeEmpty();
        var created = await runs.GetPagedListAsync(0, 10);
        created.Count.ShouldBe(2);
        created.ShouldContain(r => r.DateFrom == new DateOnly(2026, 6, 29) && r.DateTo == new DateOnly(2026, 6, 30));
        created.ShouldContain(r => r.DateFrom == new DateOnly(2026, 7, 1) && r.DateTo == new DateOnly(2026, 7, 2));
    }

    // 逐字段回填：漏一个字段就会让「只改名字」看起来像是改了别的东西，Update_Impact_Is_Empty_When_Only_The_Name_Changed 就会假绿。
    private static CreateUpdateAttendanceGroupDto ToUpdateInput(AttendanceGroupDto dto) => new()
    {
        Code = dto.Code,
        Name = dto.Name,
        WorkPattern = dto.WorkPattern,
        HolidayCalendarCode = dto.HolidayCalendarCode,
        MonthlyOvertimeCapMinutes = dto.MonthlyOvertimeCapMinutes,
        MakeupDeadlineHours = dto.MakeupDeadlineHours,
        GenerateIssues = dto.GenerateIssues,
        SettlementMode = dto.SettlementMode,
        LateAbsenceGraceMinutes = dto.LateAbsenceGraceMinutes,
        LateAbsenceStepMinutes = dto.LateAbsenceStepMinutes,
        EarlyLeaveAbsenceGraceMinutes = dto.EarlyLeaveAbsenceGraceMinutes,
        EarlyLeaveAbsenceStepMinutes = dto.EarlyLeaveAbsenceStepMinutes,
        OvertimeRules = dto.OvertimeRules
    };

    private async Task SeedCalculatedDaysAsync(Guid groupId, Guid employeeId, DateOnly from, int count)
    {
        await WithUnitOfWorkAsync(async () =>
        {
            for (var i = 0; i < count; i++)
                await _dayRepository.InsertAsync(CalculatedDay(employeeId, groupId, from.AddDays(i)));
        });
    }

    private static AttendanceDay CalculatedDay(Guid employeeId, Guid groupId, DateOnly date)
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var segment = new SegmentOutcome(0, t, t.AddHours(9), t, t.AddHours(9), t, t.AddHours(9), 540, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
        day.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, AttendanceIssueFlags.None), new[] { segment }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, Schedule.DayKind.ScheduledWorkday, groupId, null, null, null, t);
        return day;
    }
}
