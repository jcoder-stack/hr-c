using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Shouldly;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Timing;
using Volo.Abp.Validation;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class EmployeeAssignmentAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeAssignmentAppService _service;
    private readonly IAttendanceGroupAppService _groupAppService;
    private readonly IShiftAppService _shiftAppService;
    public EmployeeAssignmentAppService_Tests()
    {
        _service = GetRequiredService<IEmployeeAssignmentAppService>();
        _groupAppService = GetRequiredService<IAttendanceGroupAppService>();
        _shiftAppService = GetRequiredService<IShiftAppService>();
    }

    private static readonly OvertimeRuleDto[] Rules =
    {
        new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
        new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
        new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
    };

    private async Task<Guid> CreateGroupAsync(WorkPatternDto pattern, string code)
        => (await _groupAppService.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = code, Name = code, WorkPattern = pattern, OvertimeRules = Rules.ToList()
        })).Id;

    private async Task<Guid> CreateShiftAsync(string code)
        => (await _shiftAppService.CreateAsync(new CreateUpdateShiftDto
        {
            Code = code, Name = code, Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        })).Id;

    private static WorkPatternDto WeeklyPattern(Guid shiftId)
        => new() { Type = WorkPatternType.Weekly, ShiftId = shiftId, RestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday } };

    private async Task<(Guid AssignmentId, Guid InactiveGroupId)> SeedAssignmentAndInactiveGroupAsync()
    {
        var activeGroupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("ACTIVE1-DAY")), "AG-ACTIVE1");
        var assignment = await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = activeGroupId, EffectiveDate = new DateOnly(2026, 1, 1)
        });

        var inactiveGroupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("INACT2-DAY")), "AG-INACT2");
        await _groupAppService.DeactivateAsync(inactiveGroupId);
        return (assignment.Id, inactiveGroupId);
    }

    [Fact]
    public async Task Assignment_Anchors_Follow_The_Group_Pattern()
    {
        var dayId = await CreateShiftAsync("ANC-DAY");
        var nightId = await CreateShiftAsync("ANC-NIGHT");
        Task<EmployeeAssignmentDto> AssignAsync(Guid groupId, DateOnly anchor) => _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = groupId, EffectiveDate = new DateOnly(2026, 6, 1), AnchorDate = anchor
        });

        // 大小周与轮换按周换相位，基准必须是周一
        var alternating = await CreateGroupAsync(new WorkPatternDto
        {
            Type = WorkPatternType.AlternatingWeekly, ShiftId = dayId,
            RestDays = { DayOfWeek.Sunday }, AltRestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday }, AnchorDate = new DateOnly(2026, 6, 1)
        }, "AG-ANC-AW");
        var rotation = await CreateGroupAsync(new WorkPatternDto
        {
            Type = WorkPatternType.Rotation, Sequence = { dayId, nightId }, RestDays = { DayOfWeek.Sunday }, RotationWeeks = 2, AnchorDate = new DateOnly(2026, 6, 1)
        }, "AG-ANC-ROT");
        foreach (var groupId in new[] { alternating, rotation })
            (await Should.ThrowAsync<BusinessException>(() => AssignAsync(groupId, new DateOnly(2026, 6, 16)))).Code.ShouldBe(AttendanceErrorCodes.AssignmentAnchorNotMonday);
        (await _service.GetListAsync(new GetEmployeeAssignmentListInput { EmployeeId = AttendanceTestData.EmployeeAId })).Items.ShouldBeEmpty();
        (await AssignAsync(rotation, new DateOnly(2026, 6, 15))).AnchorDate.ShouldBe(new DateOnly(2026, 6, 15));

        var weekly = await CreateGroupAsync(WeeklyPattern(dayId), "AG-ANC-W");
        (await Should.ThrowAsync<BusinessException>(() => AssignAsync(weekly, new DateOnly(2026, 6, 1)))).Code.ShouldBe(AttendanceErrorCodes.AssignmentAnchorNotApplicable);

        // 循环排班允许任意基准日
        var cycle = await CreateGroupAsync(new WorkPatternDto
        {
            Type = WorkPatternType.Cycle, Sequence = { dayId, dayId, nightId, nightId, null, null }, AnchorDate = new DateOnly(2026, 3, 16)
        }, "AG-ANC-CY");
        var created = await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeBId, AttendanceGroupId = cycle, EffectiveDate = new DateOnly(2026, 1, 1), AnchorDate = new DateOnly(2026, 3, 18)
        });
        (await _service.GetAsync(created.Id)).AnchorDate.ShouldBe(new DateOnly(2026, 3, 18));
    }

    [Fact]
    public async Task Batch_Assignment_Rejects_Overlaps_Unless_Asked_To_Close_The_Existing_Manual_Ones()
    {
        var group1 = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH1-DAY")), "AG-BATCH1");
        var group2 = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH2-DAY")), "AG-BATCH2");
        await _service.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group1, EffectiveDate = new DateOnly(2026, 1, 1) });
        var batch = new BatchCreateEmployeeAssignmentsDto
        {
            EmployeeIds = { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, AttendanceGroupId = group2,
            EffectiveDate = new DateOnly(2026, 6, 1), CloseExistingManual = false
        };

        (await Should.ThrowAsync<BusinessException>(() => _service.CreateBatchAsync(batch))).Code.ShouldBe(AttendanceErrorCodes.AssignmentOverlap);
        (await _service.GetListAsync(new GetEmployeeAssignmentListInput { EmployeeId = AttendanceTestData.EmployeeBId })).Items.ShouldBeEmpty();

        batch.CloseExistingManual = true;
        var result = await _service.CreateBatchAsync(batch);
        result.Items.Count.ShouldBe(2);
        var list = await _service.GetListAsync(new GetEmployeeAssignmentListInput { EmployeeId = AttendanceTestData.EmployeeAId, ActiveOn = new DateOnly(2026, 5, 31) });
        list.Items.Single().AttendanceGroupId.ShouldBe(group1);
        list.Items.Single().ExpiryDate.ShouldBe(new DateOnly(2026, 5, 31));
        list.Items.Single().WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        (await _service.GetListAsync(new GetEmployeeAssignmentListInput { EmployeeId = AttendanceTestData.EmployeeBId })).Items.Single().WeComAccount.ShouldBeNull();
    }

    [Fact]
    public async Task A_One_Day_Batch_Inside_A_Running_Assignment_Splits_It_And_A_Later_Open_Batch_Closes_Every_Piece()
    {
        var running = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH-RUN-DAY")), "AG-BATCH-RUN");
        var oneDay = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH-ONE-DAY")), "AG-BATCH-ONE");
        var target = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH-NEW-DAY")), "AG-BATCH-NEW");
        var repository = GetRequiredService<IEmployeeAssignmentRepository>();
        async Task<(Guid, DateOnly, DateOnly?)[]> PeriodsAsync()
            => (await repository.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).OrderBy(a => a.EffectiveDate)
                .Select(a => (a.AttendanceGroupId, a.EffectiveDate, a.ExpiryDate)).ToArray();
        await _service.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = running, EffectiveDate = new DateOnly(2026, 8, 1) });
        var single = new BatchCreateEmployeeAssignmentsDto
        {
            EmployeeIds = { AttendanceTestData.EmployeeAId }, AttendanceGroupId = oneDay,
            EffectiveDate = new DateOnly(2026, 9, 21), ExpiryDate = new DateOnly(2026, 9, 21), CloseExistingManual = true
        };

        var preview = await _service.PreviewBatchAsync(single);
        preview.TruncateManual.ShouldHaveSingleItem().ExpiryDate.ShouldBe(new DateOnly(2026, 9, 20));
        var tail = preview.SplitManual.ShouldHaveSingleItem();
        (tail.AssignmentId, tail.AttendanceGroupName, tail.EffectiveDate, tail.ExpiryDate).ShouldBe(((Guid?)null, "AG-BATCH-RUN", new DateOnly(2026, 9, 22), (DateOnly?)null));

        await _service.CreateBatchAsync(single);
        (await PeriodsAsync()).ShouldBe(new[]
        {
            (running, new DateOnly(2026, 8, 1), (DateOnly?)new DateOnly(2026, 9, 20)),
            (oneDay, new DateOnly(2026, 9, 21), (DateOnly?)new DateOnly(2026, 9, 21)),
            (running, new DateOnly(2026, 9, 22), (DateOnly?)null)
        });

        await _service.CreateBatchAsync(new BatchCreateEmployeeAssignmentsDto
        {
            EmployeeIds = { AttendanceTestData.EmployeeAId }, AttendanceGroupId = target, EffectiveDate = new DateOnly(2026, 9, 1), CloseExistingManual = true
        });
        (await PeriodsAsync()).ShouldBe(new[]
        {
            (running, new DateOnly(2026, 8, 1), (DateOnly?)new DateOnly(2026, 8, 31)),
            (target, new DateOnly(2026, 9, 1), (DateOnly?)null)
        });
    }

    [Fact]
    public async Task The_Tail_Split_Off_An_Imported_Assignment_Stays_In_Its_Import_Batch()
    {
        var imported = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH-IMP-DAY")), "AG-BATCH-IMP");
        var target = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH-MID-DAY")), "AG-BATCH-MID");
        var repository = GetRequiredService<IEmployeeAssignmentRepository>();
        var importBatchId = Guid.NewGuid();
        await repository.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, imported,
            new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), AssignmentSource.Manual, null, importBatchId: importBatchId), autoSave: true);

        await _service.CreateBatchAsync(new BatchCreateEmployeeAssignmentsDto
        {
            EmployeeIds = { AttendanceTestData.EmployeeAId }, AttendanceGroupId = target,
            EffectiveDate = new DateOnly(2026, 9, 10), ExpiryDate = new DateOnly(2026, 9, 12), CloseExistingManual = true
        });

        // 回滚按批次删：前段与后段都得跟着原批次走，否则回滚后只剩后段，把已撤回的组留在生效状态
        (await repository.GetListByBatchAsync(importBatchId)).OrderBy(a => a.EffectiveDate)
            .Select(a => (a.EffectiveDate, a.ExpiryDate)).ShouldBe(new[]
            {
                (new DateOnly(2026, 9, 1), (DateOnly?)new DateOnly(2026, 9, 9)),
                (new DateOnly(2026, 9, 13), (DateOnly?)new DateOnly(2026, 9, 30))
            });
    }

    [Fact]
    public async Task Creating_And_Redating_Enqueue_Regeneration_From_The_Earliest_Affected_Day_To_The_Horizon()
    {
        var shiftId = await CreateShiftAsync("EQ-DAY");
        var groupId = await CreateGroupAsync(WeeklyPattern(shiftId), "AG-EQ");
        var today = LocalTime.ToLocalDate(GetRequiredService<IClock>().Now, await GetRequiredService<ITenantTimeZoneProvider>().GetAsync());
        var horizonMonths = await GetRequiredService<ISettingProvider>().GetAsync<int>(AttendanceSettings.ScheduleHorizonMonths);

        EmployeeAssignmentDto created;
        var effectiveDate = new DateOnly(2026, 1, 3);
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            created = await _service.CreateAsync(new CreateEmployeeAssignmentDto
            {
                EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = groupId, EffectiveDate = effectiveDate
            });
            var args = capture.Captured.ShouldHaveSingleItem().ShouldBeOfType<RegenerateScheduleArgs>();
            args.EmployeeIds.ShouldBe(new[] { AttendanceTestData.EmployeeAId });
            // 生效日早于今天也要覆盖那段历史，不裁到今天——否则回溯改分配时旧区间的排班永远不会被重算
            args.From.ShouldBe(effectiveDate);
            args.To.ShouldBe(today.AddMonths(horizonMonths));
        }

        // 生效日回溯到更早：旧区间和新区间都要被覆盖，并集的下界是回溯后的新生效日
        var newEffectiveDate = new DateOnly(2026, 1, 1);
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await _service.UpdateAsync(created.Id, new UpdateEmployeeAssignmentDto { AttendanceGroupId = groupId, EffectiveDate = newEffectiveDate });
            capture.Captured.ShouldHaveSingleItem().ShouldBeOfType<RegenerateScheduleArgs>().From.ShouldBe(newEffectiveDate);
        }
    }

    [Fact]
    public async Task Assignments_Cannot_Be_Created_Moved_Or_Extended_Onto_An_Inactive_Group()
    {
        // 分配指向停用组等于给这个人排了一份永远生成不出来的班
        var (assignmentId, inactiveGroupId) = await SeedAssignmentAndInactiveGroupAsync();
        var today = await GetTodayAsync();

        (await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeBId, AttendanceGroupId = inactiveGroupId, EffectiveDate = today,
        }))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(assignmentId, new UpdateEmployeeAssignmentDto
        {
            AttendanceGroupId = inactiveGroupId, EffectiveDate = today,
        }))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);

        // 分配已过期，组停用时没有任何在用分配挡着，所以能顺利停用；再把它延到将来同样不行
        var expiredGroupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("EXPIRED-DAY")), "AG-EXPIRED");
        var expired = await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeBId, AttendanceGroupId = expiredGroupId,
            EffectiveDate = today.AddDays(-30), ExpiryDate = today.AddDays(-1),
        });
        await _groupAppService.DeactivateAsync(expiredGroupId);
        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(expired.Id, new UpdateEmployeeAssignmentDto
        {
            AttendanceGroupId = expiredGroupId, EffectiveDate = today.AddDays(-30), ExpiryDate = null,
        }))).Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);
    }

    [Fact]
    public async Task WeCom_Rule_Assignments_Cannot_Be_Edited_Or_Deleted_By_Hand()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("WECOM-DAY")), "AG-WECOM");
        var repository = GetRequiredService<IEmployeeAssignmentRepository>();
        var generated = await WithUnitOfWorkAsync(() => repository.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, groupId,
            new DateOnly(2026, 1, 1), null, AssignmentSource.WeComRule, null), autoSave: true));

        (await Should.ThrowAsync<BusinessException>(() => _service.UpdateAsync(generated.Id,
            new UpdateEmployeeAssignmentDto { AttendanceGroupId = groupId, EffectiveDate = new DateOnly(2026, 2, 1) })))
            .Code.ShouldBe(AttendanceErrorCodes.WeComRuleAssignmentReadOnly);
        (await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(generated.Id))).Code.ShouldBe(AttendanceErrorCodes.WeComRuleAssignmentReadOnly);

        var stored = await WithUnitOfWorkAsync(() => repository.GetAsync(generated.Id));
        stored.EffectiveDate.ShouldBe(new DateOnly(2026, 1, 1));
    }

    [Fact]
    public async Task Update_Still_Allows_Redating_An_Assignment_That_Already_Sits_On_An_Inactive_Group()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("STALE-DAY")), "AG-STALE");
        var created = await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = groupId, EffectiveDate = new DateOnly(2026, 1, 1)
        });

        // 组是分配创建之后才停用的历史数据；DeactivateAsync 会被「组仍在用」的校验拦下，这里直接改实体模拟这种既成状态
        var groupRepository = GetRequiredService<IAttendanceGroupRepository>();
        var group = await groupRepository.GetAsync(groupId);
        group.SetActive(false);
        await groupRepository.UpdateAsync(group);

        // 修旧数据的日期不是在制造新问题，不该被拦
        var newEffectiveDate = new DateOnly(2026, 2, 1);
        var updated = await _service.UpdateAsync(created.Id, new UpdateEmployeeAssignmentDto { AttendanceGroupId = groupId, EffectiveDate = newEffectiveDate });

        updated.EffectiveDate.ShouldBe(newEffectiveDate);
    }

    [Fact]
    public async Task Keyword_Matches_The_Employee_Name_Or_Number()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("FILTER-DAY")), "AG-FILTER");
        foreach (var employeeId in new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId })
        {
            await _service.CreateAsync(new CreateEmployeeAssignmentDto
            {
                EmployeeId = employeeId, AttendanceGroupId = groupId, EffectiveDate = new DateOnly(2026, 1, 1)
            });
        }

        var result = await _service.GetListAsync(new GetEmployeeAssignmentListInput { Filter = "张" });

        result.TotalCount.ShouldBe(1);
        result.Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
    }

    [Fact]
    public async Task Previewing_A_Batch_Lists_Who_It_Touches_Without_Writing_Anything()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("BATCH1-DAY")), "AG-BATCH1");
        var effectiveDate = new DateOnly(2026, 3, 1);
        await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = groupId, EffectiveDate = effectiveDate.AddDays(-30)
        });

        var plan = await _service.PreviewBatchAsync(new BatchCreateEmployeeAssignmentsDto
        {
            EmployeeIds = { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId },
            AttendanceGroupId = groupId, EffectiveDate = effectiveDate
        });

        plan.Create.Select(c => c.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId });
        plan.Create.ShouldAllBe(c => c.AttendanceGroupName == "AG-BATCH1");
        plan.Create.Single(c => c.EmployeeId == AttendanceTestData.EmployeeAId).WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        plan.Create.Single(c => c.EmployeeId == AttendanceTestData.EmployeeBId).WeComAccount.ShouldBeNull();
        var truncation = plan.TruncateManual.ShouldHaveSingleItem();
        truncation.EmployeeName.ShouldBe(AttendanceTestData.EmployeeAName);
        truncation.ExpiryDate.ShouldBe(effectiveDate.AddDays(-1));

        // 预览只算不写：张三那条分配还是原来的开口区间，李四一条都没有
        var repository = GetRequiredService<IEmployeeAssignmentRepository>();
        (await repository.GetListByEmployeeAsync(AttendanceTestData.EmployeeAId)).ShouldHaveSingleItem().ExpiryDate.ShouldBeNull();
        (await repository.GetListByEmployeeAsync(AttendanceTestData.EmployeeBId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_List_Filters_By_Department_Including_Sub_Departments_And_By_Source()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("SCOPE2-DAY")), "AG-SCOPE2");
        var repository = GetRequiredService<IEmployeeAssignmentRepository>();
        var effectiveDate = new DateOnly(2026, 1, 1);
        await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = groupId, EffectiveDate = effectiveDate
        });
        await repository.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, AttendanceTestData.EmployeeBId, groupId, effectiveDate, null, AssignmentSource.DepartmentRule, Guid.NewGuid()), autoSave: true);

        // 张三在平台组，李四在其父部门研发中心
        (await _service.GetListAsync(new GetEmployeeAssignmentListInput { DepartmentId = AttendanceTestData.DepartmentChildId }))
            .Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        (await _service.GetListAsync(new GetEmployeeAssignmentListInput { DepartmentId = AttendanceTestData.DepartmentRootId }))
            .TotalCount.ShouldBe(2);
        (await _service.GetListAsync(new GetEmployeeAssignmentListInput { Source = AssignmentSource.DepartmentRule }))
            .Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
    }

    [Fact]
    public async Task The_Excluded_Without_Manual_Scenario_Lists_Current_Exclusions_Until_A_Manual_Assignment_Exists()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("SCEN1-DAY")), "AG-SCEN1");
        var today = await GetTodayAsync();
        var rules = GetRequiredService<IAssignmentRuleAppService>();
        await rules.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, AttendanceGroupId = groupId,
            EffectiveDate = today, ExcludedEmployeeIds = { AttendanceTestData.EmployeeBId }
        });
        // 规则昨天就失效了，今天不管任何人；它的排除名单不该再让张三显得缺一条手工分配
        await rules.CreateAsync(new CreateUpdateAssignmentRuleDto
        {
            DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, AttendanceGroupId = groupId,
            EffectiveDate = today.AddDays(-30), ExpiryDate = today.AddDays(-1), ExcludedEmployeeIds = { AttendanceTestData.EmployeeAId }
        });

        var input = new GetAssignmentScenarioListInput { Scenario = AssignmentScenario.ExcludedWithoutManual };
        (await _service.GetScenarioListAsync(input)).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);

        await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeBId, AttendanceGroupId = groupId, EffectiveDate = today
        });

        (await _service.GetScenarioListAsync(input)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_Expiring_Soon_Scenario_Refuses_To_Guess_How_Many_Days_Count_As_Soon()
    {
        await Should.ThrowAsync<AbpValidationException>(() => _service.GetScenarioListAsync(
            new GetAssignmentScenarioListInput { Scenario = AssignmentScenario.ExpiringSoon }));
    }

    [Fact]
    public async Task The_Excluded_Without_Manual_Scenario_Also_Reads_Tag_Rule_Exclusions_Of_Current_Members()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("SCEN3-DAY")), "AG-SCEN3");
        var today = await GetTodayAsync();
        var tags = GetRequiredService<IEmployeeTagAppService>();
        var tag = await tags.CreateAsync(new CreateUpdateEmployeeTagDto { Name = "SCEN3", IsActive = true });
        await tags.AddEmployeesAsync(tag.Id, new AddTagEmployeesDto { EmployeeIds = { AttendanceTestData.EmployeeBId } });
        // 张三也在排除名单上，但他不是这个标签的成员，这条规则本来就不管他
        var rule = AssignmentRule.ForTag(Guid.NewGuid(), null, groupId, tag.Id, today, null, priority: 0)
            .SetExcluded(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId });
        await GetRequiredService<IAssignmentRuleRepository>().InsertAsync(rule, autoSave: true);

        var item = (await _service.GetScenarioListAsync(new GetAssignmentScenarioListInput { Scenario = AssignmentScenario.ExcludedWithoutManual }))
            .Items.ShouldHaveSingleItem();
        item.EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
        item.RuleId.ShouldBe(rule.Id);
    }

    [Fact]
    public async Task A_Manual_Assignment_Over_A_Tag_Rule_Assignment_Counts_As_Overriding_A_Rule()
    {
        var groupId = await CreateGroupAsync(WeeklyPattern(await CreateShiftAsync("SCEN4-DAY")), "AG-SCEN4");
        var today = await GetTodayAsync();
        var ruleId = Guid.NewGuid();
        await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(
            new EmployeeAssignment(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, groupId, today, null, AssignmentSource.TagRule, ruleId), autoSave: true);
        await _service.CreateAsync(new CreateEmployeeAssignmentDto
        {
            EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = groupId, EffectiveDate = today
        });

        var item = (await _service.GetScenarioListAsync(new GetAssignmentScenarioListInput { Scenario = AssignmentScenario.ManualOverridesRule }))
            .Items.ShouldHaveSingleItem();
        item.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        item.RuleId.ShouldBe(ruleId);
    }

}
