using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using Shouldly;
using Volo.Abp;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class ScheduleOverrideAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IScheduleOverrideAppService _service;
    private readonly IShiftAppService _shiftAppService;
    private readonly IShiftRepository _shiftRepository;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IEmployeeAssignmentAppService _assignmentAppService;
    private readonly IEmployeeDayScheduleRepository _scheduleRepository;

    public ScheduleOverrideAppService_Tests()
    {
        _service = GetRequiredService<IScheduleOverrideAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
        _shiftRepository = GetRequiredService<IShiftRepository>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _assignmentAppService = GetRequiredService<IEmployeeAssignmentAppService>();
        _scheduleRepository = GetRequiredService<IEmployeeDayScheduleRepository>();
    }

    /// <summary>两名员工同组，周一到周五上班、周六周日休息。</summary>
    private async Task<(Guid EmpA, Guid EmpB, Guid GroupId)> SeedTwoAssignedEmployeesAsync()
    {
        var shift = await _shiftAppService.CreateAsync(new CreateUpdateShiftDto
        {
            Code = "DAY", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await _groupAppService.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "AG-OV", Name = "覆盖测试组",
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
            }
        });

        await _assignmentAppService.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 1, 1)
        });
        await _assignmentAppService.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeBId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 1, 1)
        });

        return (AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId, group.Id);
    }

    /// <summary>封账定格了汇总，建覆盖触发的自动重排同样不得改写封账月的排班行——覆盖本身可以照常写入，
    /// 但那天的排班行必须维持封账前的样子，否则明细与汇总对不上账。</summary>
    [Fact]
    public async Task CreateBatch_Leaves_Closed_Period_Days_Untouched()
    {
        var (empA, _, _) = await SeedTwoAssignedEmployeesAsync();
        var scheduleAppService = GetRequiredService<IScheduleAppService>();
        var closedMonthDay = new DateOnly(2026, 3, 16);   // 周一，模式下为工作日
        await scheduleAppService.GenerateAsync(new GenerateScheduleInput
        {
            EmployeeIds = { empA }, From = new DateOnly(2026, 3, 1), To = new DateOnly(2026, 3, 31)
        });

        var period = new Settlement.AttendancePeriod(Guid.NewGuid(), null, "2026-03", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        period.Close(null, new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), 480);
        await GetRequiredService<Settlement.IAttendancePeriodRepository>().InsertAsync(period, autoSave: true);

        var before = (await _scheduleRepository.GetListAsync(empA, closedMonthDay, closedMonthDay)).Single();

        await _service.CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.Employee, TargetIds = { empA },
            From = closedMonthDay, To = closedMonthDay, Kind = ScheduleOverrideKind.RestDay
        });

        var after = (await _scheduleRepository.GetListAsync(empA, closedMonthDay, closedMonthDay)).Single();
        after.Kind.ShouldBe(before.Kind);
        after.ShiftId.ShouldBe(before.ShiftId);
        after.DecidedBy.ShouldBe(before.DecidedBy);
        after.Version.ShouldBe(before.Version);
    }

    [Fact]
    public async Task CreateBatch_Writes_The_Same_Override_For_Every_Target_And_Delete_Regenerates_Back_To_Pattern()
    {
        var (empA, empB, _) = await SeedTwoAssignedEmployeesAsync();
        var monday = new DateOnly(2026, 6, 1);

        var result = await _service.CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.Employee, TargetIds = { empA, empB },
            From = monday, To = monday.AddDays(1), Kind = ScheduleOverrideKind.RestDay
        });

        result.Items.Count.ShouldBe(4);
        result.Items.Select(x => x.TargetId).Distinct().Count().ShouldBe(2);
        var scheduleA = await _scheduleRepository.GetListAsync(empA, monday, monday.AddDays(1));
        scheduleA.ShouldAllBe(d => d.Kind == DayKind.RestDay && d.DecidedBy == ScheduleDecidedBy.EmployeeOverride);

        await _service.DeleteAsync(result.Items.Single(x => x.TargetId == empA && x.Date == monday).Id);

        var day = (await _scheduleRepository.GetListAsync(empA, monday, monday)).ShouldHaveSingleItem();
        day.Kind.ShouldBe(DayKind.ScheduledWorkday);
        day.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);
    }

    [Fact]
    public async Task Should_Expand_Range_To_Daily_Overrides_Upsert_And_Delete_By_Range()
    {
        var groupId = Guid.NewGuid();
        var result = await _service.CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.AttendanceGroup,
            TargetIds = { groupId },
            From = new DateOnly(2026, 10, 1),
            To = new DateOnly(2026, 10, 3),
            Kind = ScheduleOverrideKind.RestDay,
            Reason = "国庆停产"
        });
        result.Items.Count.ShouldBe(3);

        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "STD", "标准班", new[] { new CheckInSegment(0, TimeSpan.FromHours(9), TimeSpan.FromHours(18)) }, 10, 0);
        await _shiftRepository.InsertAsync(shift, autoSave: true);

        var again = await _service.CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.AttendanceGroup,
            TargetIds = { groupId },
            From = new DateOnly(2026, 10, 3),
            To = new DateOnly(2026, 10, 3),
            Kind = ScheduleOverrideKind.ScheduledWorkday,
            ShiftId = shift.Id
        });
        again.Items.Single().Kind.ShouldBe(ScheduleOverrideKind.ScheduledWorkday);

        var list = await _service.GetListAsync(new GetScheduleOverrideListInput
        {
            Scope = ScheduleOverrideScope.AttendanceGroup,
            TargetId = groupId,
            From = new DateOnly(2026, 10, 1),
            To = new DateOnly(2026, 10, 31)
        });
        list.Items.Count.ShouldBe(3);

        await _service.DeleteRangeAsync(ScheduleOverrideScope.AttendanceGroup, groupId, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 3));
        (await _service.GetListAsync(new GetScheduleOverrideListInput
        {
            Scope = ScheduleOverrideScope.AttendanceGroup, TargetId = groupId, From = new DateOnly(2026, 10, 1), To = new DateOnly(2026, 10, 31)
        })).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Should_Reject_Oversized_Ranges_And_An_Unknown_Shift()
    {
        Task<Volo.Abp.Application.Dtos.ListResultDto<ScheduleOverrideDto>> Create(ScheduleOverrideScope scope, int targets, DateOnly from, DateOnly to, Guid? shiftId = null)
        {
            var input = new BatchScheduleOverrideDto
            {
                Scope = scope, From = from, To = to,
                Kind = shiftId == null ? ScheduleOverrideKind.RestDay : ScheduleOverrideKind.ScheduledWorkday, ShiftId = shiftId
            };
            input.TargetIds.AddRange(Enumerable.Range(0, targets).Select(_ => Guid.NewGuid()));
            return _service.CreateBatchAsync(input);
        }

        (await Should.ThrowAsync<BusinessException>(() => Create(ScheduleOverrideScope.Employee, 1, new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 3))))
            .Code.ShouldBe(AttendanceErrorCodes.ScheduleRangeTooLarge);
        // 200 人 × 32 天超过 6200 人日
        (await Should.ThrowAsync<BusinessException>(() => Create(ScheduleOverrideScope.Employee, 200, new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1))))
            .Code.ShouldBe(AttendanceErrorCodes.ScheduleRangeTooLarge);
        // 组范围最多 92 天
        (await Should.ThrowAsync<BusinessException>(() => Create(ScheduleOverrideScope.AttendanceGroup, 1, new DateOnly(2026, 1, 1), new DateOnly(2026, 4, 4))))
            .Code.ShouldBe(AttendanceErrorCodes.ScheduleRangeTooLarge);
        var from = new DateOnly(2026, 1, 1);
        (await Should.ThrowAsync<BusinessException>(() => _service.DeleteRangeAsync(ScheduleOverrideScope.Employee, Guid.NewGuid(), from, from.AddDays(AttendanceConsts.MaxScheduleRangeDays + 1))))
            .Code.ShouldBe(AttendanceErrorCodes.ScheduleRangeTooLarge);
        (await Should.ThrowAsync<BusinessException>(() => Create(ScheduleOverrideScope.Employee, 1, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1), Guid.NewGuid())))
            .Code.ShouldBe(AttendanceErrorCodes.ShiftNotFound);
    }

    [Fact]
    public async Task Create_And_Preview_Reject_A_Group_Workday_Without_Shift_On_A_Pattern_Rest_Day()
    {
        var (_, _, groupId) = await SeedTwoAssignedEmployeesAsync();
        var input = new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.AttendanceGroup, TargetIds = { groupId },
            From = new DateOnly(2026, 6, 1), To = new DateOnly(2026, 6, 6),   // 周一..周六，周六模式为休息
            Kind = ScheduleOverrideKind.ScheduledWorkday
        };

        (await Should.ThrowAsync<BusinessException>(() => _service.CreateBatchAsync(input))).Code.ShouldBe(AttendanceErrorCodes.ScheduleOverrideShiftRequired);
        (await Should.ThrowAsync<BusinessException>(() => _service.PreviewBatchAsync(input))).Code.ShouldBe(AttendanceErrorCodes.ScheduleOverrideShiftRequired);
    }

    /// <summary>组自身相位在该日是上班，但组内一名成员的分配基准往后错开一周，同一天对她是休息——组覆盖沿用模式班次时要提前发现，并点名是谁。</summary>
    [Fact]
    public async Task Should_Reject_Group_Override_And_Name_The_Employee_When_A_Phase_Offset_Member_Would_Have_No_Shift()
    {
        var shift = await _shiftAppService.CreateAsync(new CreateUpdateShiftDto
        {
            Code = "AW-DAY", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await _groupAppService.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "AG-PHASE", Name = "大小周错峰组",
            WorkPattern = new WorkPatternDto
            {
                Type = WorkPatternType.AlternatingWeekly, ShiftId = shift.Id,
                RestDays = { DayOfWeek.Sunday }, AltRestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday },
                AnchorDate = new DateOnly(2026, 3, 16)
            },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
            }
        });

        await _assignmentAppService.CreateAsync(new CreateEmployeeAssignmentDto
        { EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 1, 1) });
        // 相位往后挪一周：组默认相位这天是上班，这名员工是休息
        await _assignmentAppService.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeBId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2026, 1, 1),
            AnchorDate = new DateOnly(2026, 3, 23)
        });

        var saturday = new DateOnly(2026, 3, 21);
        var ex = await Should.ThrowAsync<BusinessException>(() => _service.CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.AttendanceGroup,
            TargetIds = { group.Id },
            From = saturday, To = saturday,
            Kind = ScheduleOverrideKind.ScheduledWorkday
        }));
        ex.Code.ShouldBe(AttendanceErrorCodes.ScheduleOverrideShiftRequired);
        ex.Data["EmployeeId"].ShouldBe(AttendanceTestData.EmployeeBId);

        var list = await _service.GetListAsync(new GetScheduleOverrideListInput
        { Scope = ScheduleOverrideScope.AttendanceGroup, TargetId = group.Id, From = saturday, To = saturday });
        list.Items.ShouldBeEmpty();   // 预检失败，什么都没写
    }

    /// <summary>
    /// 错峰基准的分配在被检查的那天已经过期（不再 IsActiveOn），预检不应该拿这条死掉的分配去和当天比对——
    /// 组自身相位这天是上班，覆盖应当被接受，即便同一名员工历史上曾有一条错峰分配会让这天变成休息。
    /// </summary>
    [Fact]
    public async Task Should_Accept_Group_Override_When_The_Offset_Anchor_Assignment_Is_Not_Active_On_The_Checked_Day()
    {
        var shift = await _shiftAppService.CreateAsync(new CreateUpdateShiftDto
        {
            Code = "AW-DAY2", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await _groupAppService.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "AG-PHASE2", Name = "大小周错峰组2",
            WorkPattern = new WorkPatternDto
            {
                Type = WorkPatternType.AlternatingWeekly, ShiftId = shift.Id,
                RestDays = { DayOfWeek.Sunday }, AltRestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday },
                AnchorDate = new DateOnly(2026, 3, 16)
            },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
            }
        });

        // 分配只在当周周一到周四生效（周五起已过期），错峰基准比组默认基准晚一周，工作日不受相位影响所以此时不冲突；
        // 错峰基准会让同一周的周六（2026-03-21）变成休息，但那天她早已不在这条分配上生效，不该被拿来比对。
        // 分配的生效期与覆盖区间的起点重叠，才会被 GetListByGroupInRangeAsync 按“区间重叠”捞出来——这正是要回归的口径。
        await _assignmentAppService.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id,
            EffectiveDate = new DateOnly(2026, 3, 16), ExpiryDate = new DateOnly(2026, 3, 19),
            AnchorDate = new DateOnly(2026, 3, 23)
        });

        var saturday = new DateOnly(2026, 3, 21);
        var result = await _service.CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.AttendanceGroup,
            TargetIds = { group.Id },
            From = new DateOnly(2026, 3, 16), To = saturday,   // 区间与那条已过期分配的生效期重叠，但覆盖检查只看当天生效的分配
            Kind = ScheduleOverrideKind.ScheduledWorkday
        });

        result.Items.ShouldNotBeEmpty();
        var list = await _service.GetListAsync(new GetScheduleOverrideListInput
        { Scope = ScheduleOverrideScope.AttendanceGroup, TargetId = group.Id, From = saturday, To = saturday });
        list.Items.ShouldHaveSingleItem().Kind.ShouldBe(ScheduleOverrideKind.ScheduledWorkday);
    }

    [Fact]
    public async Task Keyword_Matches_The_Employee_Name_Or_Number()
    {
        var (empA, empB, _) = await SeedTwoAssignedEmployeesAsync();
        var monday = new DateOnly(2026, 4, 6);
        await _service.CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.Employee, TargetIds = { empA, empB },
            From = monday, To = monday, Kind = ScheduleOverrideKind.RestDay
        });

        var result = await _service.GetListAsync(new GetScheduleOverrideListInput { From = monday, To = monday, Filter = "张" });

        result.TotalCount.ShouldBe(1);
        result.Items.ShouldHaveSingleItem().TargetId.ShouldBe(empA);
    }

    /// <summary>调班一笔写两条：周六随考勤组排上班、周一休息（不算出勤），两天都重排成覆盖。两天事先都没生成排班，先按规则生成再判断，只动这两天。</summary>
    [Fact]
    public async Task Swap_Writes_A_Workday_And_A_Rest_Day_And_Regenerates_Both()
    {
        var (empA, _, _) = await SeedTwoAssignedEmployeesAsync();
        var saturday = new DateOnly(2026, 6, 6);
        var monday = new DateOnly(2026, 6, 8);

        var result = await _service.SwapAsync(new SwapScheduleDaysDto { EmployeeId = empA, WorkDate = saturday, RestDate = monday, Reason = "周六换周一" });

        result.Items.Select(x => (x.Date, x.Kind)).ShouldBe(new[] { (saturday, ScheduleOverrideKind.ScheduledWorkday), (monday, ScheduleOverrideKind.RestDay) });
        result.Items.ShouldAllBe(x => x.Reason == "周六换周一");
        var days = (await _scheduleRepository.GetListAsync(empA, saturday, monday)).ToDictionary(d => d.Date);
        days[saturday].Kind.ShouldBe(DayKind.ScheduledWorkday);
        days[saturday].ShiftId.ShouldNotBeNull();
        days[monday].Kind.ShouldBe(DayKind.RestDay);
        new[] { days[saturday], days[monday] }.ShouldAllBe(d => d.DecidedBy == ScheduleDecidedBy.EmployeeOverride);
        days.ContainsKey(saturday.AddDays(1)).ShouldBeFalse();
    }

    /// <summary>调班是一对：同一天、两天原本同为上班或同为休息（还没生成排班的按规则判断）、任一天不在职、或任一天已封账，整笔拒绝，一条覆盖都不留。</summary>
    [Theory]
    [InlineData("2026-06-06", "2026-06-06", AttendanceErrorCodes.ScheduleSwapSameDay)]
    [InlineData("2026-06-09", "2026-06-08", AttendanceErrorCodes.ScheduleSwapNotOpposite)]
    [InlineData("2026-06-06", "2026-06-07", AttendanceErrorCodes.ScheduleSwapNotOpposite)]
    [InlineData("2026-06-20", "2026-06-21", AttendanceErrorCodes.ScheduleSwapNotOpposite)]
    [InlineData("2026-07-04", "2026-06-29", AttendanceErrorCodes.ScheduleSwapNotEmployed)]
    [InlineData("2026-06-06", "2026-03-31", AttendanceErrorCodes.PeriodClosed)]
    [InlineData("2026-03-28", "2026-06-08", AttendanceErrorCodes.PeriodClosed)]
    public async Task Swap_Is_Refused_As_A_Whole(string workDate, string restDate, string code)
    {
        var (empA, _, _) = await SeedTwoAssignedEmployeesAsync();
        var period = new Settlement.AttendancePeriod(Guid.NewGuid(), null, "2026-03", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        period.Close(null, new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), 480);
        await GetRequiredService<Settlement.IAttendancePeriodRepository>().InsertAsync(period, autoSave: true);
        await GenerateAsync(empA, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 14));
        var employees = GetRequiredService<Directory.IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var a = await employees.GetAsync(empA);
            await employees.UpdateAsync(a.CorrectHireDate(new DateOnly(2026, 1, 1)).Terminate(new DateOnly(2026, 6, 30)));
        });

        var error = await Should.ThrowAsync<BusinessException>(() => _service.SwapAsync(new SwapScheduleDaysDto
        {
            EmployeeId = empA, WorkDate = DateOnly.Parse(workDate), RestDate = DateOnly.Parse(restDate)
        }));

        error.Code.ShouldBe(code);
        (await GetRequiredService<IScheduleOverrideRepository>().GetListInRangeAsync(new[] { empA }, new DateOnly(2026, 3, 1), new DateOnly(2026, 6, 30))).ShouldBeEmpty();
    }

    private async Task GenerateAsync(Guid employeeId, DateOnly from, DateOnly to)
        => await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { employeeId }, From = from, To = to });

    private async Task InsertCalculatedDayAsync(Guid employeeId, DateOnly date)
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var seg = new SegmentOutcome(0, t, t.AddHours(9), t, t.AddHours(9), t, t.AddHours(9), 540, 0, 0, 0, 0, 0, AttendanceIssueFlags.None);
        day.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, AttendanceIssueFlags.None), new[] { seg },
            Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()), 1, DayKind.ScheduledWorkday, null, null, null, null, t);
        await GetRequiredService<IAttendanceDayRepository>().InsertAsync(day, autoSave: true);
    }

    /// <summary>预览只干跑：逐日报出改动、未变、算过与解析不出班次的日子，库里的覆盖与排班行一条都不动。</summary>
    [Fact]
    public async Task PreviewBatch_Classifies_Each_Day_Without_Writing()
    {
        var (empA, _, _) = await SeedTwoAssignedEmployeesAsync();
        var monday = new DateOnly(2026, 6, 1);
        var friday = monday.AddDays(4);
        await GenerateAsync(empA, monday, monday.AddDays(6));
        await InsertCalculatedDayAsync(empA, monday);
        BatchScheduleOverrideDto Input(DateOnly from, DateOnly to, ScheduleOverrideKind kind)
            => new() { Scope = ScheduleOverrideScope.Employee, TargetIds = { empA }, From = from, To = to, Kind = kind };

        var plan = await _service.PreviewBatchAsync(Input(monday, monday.AddDays(1), ScheduleOverrideKind.RestDay));
        plan.ChangedDays.ShouldBe(2);
        plan.Employees.ShouldBe(1);
        plan.Days.Count.ShouldBe(2);
        plan.Days.ShouldAllBe(d => d.EmployeeId == empA && d.Changed && d.FromKind == DayKind.ScheduledWorkday && d.FromShiftName == "白班"
                                   && d.ToKind == DayKind.RestDay && d.ToShiftName == null);
        plan.Days[0].EmployeeName.ShouldBe(AttendanceTestData.EmployeeAName);
        plan.Days[0].WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        // 已有日结果的日子改了排班要重算，只把「改了且算过」的日子计入合计
        plan.Days.Single(d => d.Date == monday).Calculated.ShouldBeTrue();
        plan.Days.Single(d => d.Date == monday.AddDays(1)).Calculated.ShouldBeFalse();
        plan.CalculatedDays.ShouldBe(1);

        // 周五上班，周六周日本来就休息
        var rest = await _service.PreviewBatchAsync(Input(friday, friday.AddDays(2), ScheduleOverrideKind.RestDay));
        rest.ChangedDays.ShouldBe(1);
        rest.UnchangedDays.ShouldBe(2);
        rest.Days.Where(d => d.Date > friday).ShouldAllBe(d => !d.Changed && d.FromKind == DayKind.RestDay && d.ToKind == DayKind.RestDay);

        // 改成上班却不给班次＝随考勤组：模式为休息的周末也排成组的上班班次
        var workday = await _service.PreviewBatchAsync(Input(friday, friday.AddDays(2), ScheduleOverrideKind.ScheduledWorkday));
        workday.Days.Where(d => d.Date > friday).ShouldAllBe(d => d.Changed && !d.Unresolved && d.FromKind == DayKind.RestDay && d.ToKind == DayKind.ScheduledWorkday && d.ToShiftName == "白班");
        workday.ChangedDays.ShouldBe(2);
        workday.UnchangedDays.ShouldBe(1);

        (await GetRequiredService<IScheduleOverrideRepository>().GetListInRangeAsync(new[] { empA }, monday, monday.AddDays(6))).ShouldBeEmpty();
        (await _scheduleRepository.GetListAsync(empA, monday, friday))
            .ShouldAllBe(d => d.Kind == DayKind.ScheduledWorkday && d.DecidedBy == ScheduleDecidedBy.Pattern);
    }

    /// <summary>封账日生成器本就跳过，预览照实报出封账、不算改动，目标状态就是现状。</summary>
    [Fact]
    public async Task PreviewBatch_Reports_Closed_Period_Days_As_Closed_Not_Changed()
    {
        var (empA, _, _) = await SeedTwoAssignedEmployeesAsync();
        await GenerateAsync(empA, new DateOnly(2026, 3, 1), new DateOnly(2026, 4, 30));
        var period = new Settlement.AttendancePeriod(Guid.NewGuid(), null, "2026-03", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        period.Close(null, new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), 480);
        await GetRequiredService<Settlement.IAttendancePeriodRepository>().InsertAsync(period, autoSave: true);
        var lastClosedDay = new DateOnly(2026, 3, 31);   // 周二

        var plan = await _service.PreviewBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.Employee, TargetIds = { empA },
            From = lastClosedDay, To = lastClosedDay.AddDays(1), Kind = ScheduleOverrideKind.RestDay
        });

        var closed = plan.Days.Single(d => d.Date == lastClosedDay);
        closed.Closed.ShouldBeTrue();
        closed.Changed.ShouldBeFalse();
        closed.ToKind.ShouldBe(DayKind.ScheduledWorkday);
        plan.ClosedDays.ShouldBe(1);
        plan.ChangedDays.ShouldBe(1);
    }

    /// <summary>组范围只列出当天解析落在该组的人，其他组的人不出现在预览里。</summary>
    [Fact]
    public async Task PreviewBatch_Group_Scope_Lists_Only_Members_Of_The_Group()
    {
        var (empA, empB, groupId) = await SeedTwoAssignedEmployeesAsync();
        var shift = await _shiftRepository.FindByCodeAsync("DAY");
        var otherGroup = await _groupAppService.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "AG-OTHER", Name = "其他组",
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift!.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
            }
        });
        var empC = Guid.NewGuid();
        await GetRequiredService<Directory.IEmployeeRepository>().InsertAsync(new Directory.Employee(empC, null, "丙"), autoSave: true);
        await _assignmentAppService.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = empC, AttendanceGroupId = otherGroup.Id, EffectiveDate = new DateOnly(2026, 1, 1) });
        var monday = new DateOnly(2026, 6, 1);
        foreach (var employeeId in new[] { empA, empB, empC })
            await GenerateAsync(employeeId, monday, monday);

        var plan = await _service.PreviewBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.AttendanceGroup, TargetIds = { groupId },
            From = monday, To = monday, Kind = ScheduleOverrideKind.RestDay
        });

        plan.Employees.ShouldBe(2);
        plan.Days.Select(d => d.EmployeeId).ShouldBe(new[] { empA, empB }, ignoreOrder: true);
        plan.ChangedDays.ShouldBe(2);
        (await GetRequiredService<IScheduleOverrideRepository>().GetListInRangeAsync(new[] { groupId }, monday, monday)).ShouldBeEmpty();
    }
}
