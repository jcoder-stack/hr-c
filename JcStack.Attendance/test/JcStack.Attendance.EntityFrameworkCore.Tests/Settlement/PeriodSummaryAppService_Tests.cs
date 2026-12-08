using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Shouldly;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class PeriodSummaryAppService_Tests : PeriodTestBase
{
    private readonly IPeriodSummaryAppService _summaries;
    private readonly IPeriodAppService _periodsForSummary;

    public PeriodSummaryAppService_Tests()
    {
        _summaries = GetRequiredService<IPeriodSummaryAppService>();
        _periodsForSummary = GetRequiredService<IPeriodAppService>();
    }

    /// <summary>UTC = 本地 − 8h（Asia/Shanghai）。</summary>
    private async Task PunchAsync(Guid employeeId, DateOnly date, params string[] times)
    {
        var punches = GetRequiredService<IPunchRecordRepository>();
        foreach (var time in times)
        {
            var parts = time.Split(':');
            var localMinutes = int.Parse(parts[0]) * 60 + int.Parse(parts[1]);
            var utc = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(localMinutes - 8 * 60);
            await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, utc, PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date:yyyy-MM-dd}|{time}", null, null)));
        }
    }

    [Fact]
    public async Task Should_Page_Summaries_With_Department_Filter_And_Sorting_And_Build_Employee_View()
    {
        // A 在 DepartmentChild（研发中心/平台组），B 在 DepartmentRoot；A 有 3 天正常打卡、其余无卡
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1)); var groupB = await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:00", "17:30"); await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 2), "08:00", "17:30"); await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 3), "08:10", "17:30");
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _periodsForSummary.SummarizeAsync("2025-12");

        var all = await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { Sorting = "IssueDays desc", MaxResultCount = 10 });
        all.TotalCount.ShouldBe(2); all.Items[0].EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId); all.Items[0].IssueDays.ShouldBe(23); all.Items[1].IssueDays.ShouldBe(21); all.Items[1].LateCount.ShouldBe(1);
        all.Items[0].AbsentDays.ShouldBe(23.00m);
        all.Items[0].EmployeeName.ShouldNotBeNullOrEmpty(); all.Items[0].DepartmentName.ShouldBe("研发中心");
        all.Items[0].WeComAccount.ShouldBeNull(); all.Items[1].WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        // 默认按部门排序：A 在研发中心/平台组、B 在研发中心；部门名与考勤组名来自汇总行快照
        var byDepartment = await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { MaxResultCount = 10 });
        byDepartment.Items.Select(i => i.DepartmentName).ShouldBe(new[] { "研发中心", "研发中心/平台组" });
        byDepartment.Items[0].EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId); byDepartment.Items[0].AttendanceGroupName.ShouldNotBeNullOrEmpty();
        (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { Sorting = "DepartmentName desc", MaxResultCount = 10 }))
            .Items[0].EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        var child = await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { DepartmentId = AttendanceTestData.DepartmentChildId, MaxResultCount = 10 });
        child.TotalCount.ShouldBe(1); child.Items.Single().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        var root = await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, MaxResultCount = 10 });
        root.TotalCount.ShouldBe(2);
        // 关键字与部门范围取交集；没人命中时为空
        var keyword = await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { DepartmentId = AttendanceTestData.DepartmentRootId, Filter = AttendanceTestData.EmployeeAName, MaxResultCount = 10 });
        keyword.TotalCount.ShouldBe(1); keyword.Items.Single().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { Filter = "没有这个人", MaxResultCount = 10 })).TotalCount.ShouldBe(0);
        // 考勤组筛选：只留周期内分到该组的员工，与部门集合取交集
        var byGroup = await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { AttendanceGroupId = groupB, MaxResultCount = 10 });
        byGroup.TotalCount.ShouldBe(1); byGroup.Items.Single().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
        (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { DepartmentIds = { AttendanceTestData.DepartmentChildId }, IncludeSubDepartments = false, AttendanceGroupId = groupB, MaxResultCount = 10 })).TotalCount.ShouldBe(0);

        // 2025-12 已汇总但未封账（Open）：单人视图现算，不读落库快照，但数值应与投影一致
        var view = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        view.IsSnapshot.ShouldBeFalse(); view.Summary.ActualWorkDays.ShouldBe(23.00m - view.Summary.AbsentDays); view.Summary.AbsentDays.ShouldBeLessThanOrEqualTo(23m);
        var projected = all.Items[1];
        view.Summary.AbsentDays.ShouldBe(projected.AbsentDays); view.Summary.ActualWorkDays.ShouldBe(projected.ActualWorkDays); view.Summary.IssueDays.ShouldBe(projected.IssueDays); view.Summary.LateCount.ShouldBe(projected.LateCount);
        view.Days.Count.ShouldBe(31); view.Days.Count(d => d.Kind == DayKind.ScheduledWorkday).ShouldBe(23);
        var d1 = view.Days.Single(d => d.Date == new DateOnly(2025, 12, 1)); d1.Calculated.ShouldBeTrue(); d1.Segments.Single().CheckInLocal.ShouldBe(new DateTime(2025, 12, 1, 8, 0, 0)); d1.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        view.Days.Single(d => d.Date == new DateOnly(2025, 12, 3)).LateMinutes.ShouldBe(10);

        // 周期已结束，封账后单人视图改读落库快照
        await _periodsForSummary.CloseAsync("2025-12");
        var closedView = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        closedView.IsSnapshot.ShouldBeTrue(); closedView.Summary.AbsentDays.ShouldBe(view.Summary.AbsentDays); closedView.Summary.ActualWorkDays.ShouldBe(view.Summary.ActualWorkDays);

        // 未封账的 1 月：单人视图即时计算；整期重算收尾会把落库汇总一并刷新，HR 不用再点一次汇总
        await _periodsForSummary.RecalculateAsync("2026-01", new RecalculatePeriodInput());
        var jan = await _summaries.GetEmployeeAsync("2026-01", AttendanceTestData.EmployeeAId);
        jan.IsSnapshot.ShouldBeFalse(); jan.Days.Single(d => d.Date == new DateOnly(2026, 1, 15)).CalculatedReason.ShouldBe(CalculatedReason.NotEnded);
        (await _summaries.GetListAsync("2026-01", new GetPeriodSummaryListInput { MaxResultCount = 10 })).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Should_Return_Day_Facts_Paged_By_Employee_And_Filtered_By_Department_Group_And_Employee()
    {
        var a = AttendanceTestData.EmployeeAId; var b = AttendanceTestData.EmployeeBId;
        var groupA = await SeedGroupAsync(a, new DateOnly(2025, 12, 1)); var groupB = await SeedGroupAsync(b, new DateOnly(2025, 12, 1));
        var sunday = new DateOnly(2025, 12, 7);
        await GetRequiredService<IScheduleOverrideAppService>().CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.Employee, TargetIds = { a }, From = sunday, To = sunday, Kind = ScheduleOverrideKind.RestDay
        });
        await PunchAsync(a, new DateOnly(2025, 12, 1), "08:00", "17:30"); await PunchAsync(a, new DateOnly(2025, 12, 2), "08:10", "17:30");
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var all = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { MaxResultCount = 100 });
        all.TotalCount.ShouldBe(2);
        all.Items.Select(i => i.EmployeeId).Distinct().Count().ShouldBe(2);
        all.Items.ShouldBe(all.Items.OrderBy(i => i.EmployeeId).ThenBy(i => i.Date).ToList());

        var firstPage = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { MaxResultCount = 1 });
        firstPage.TotalCount.ShouldBe(2);
        var pageOwner = firstPage.Items.Select(i => i.EmployeeId).Distinct().Single();
        firstPage.Items.Count.ShouldBe(all.Items.Count(i => i.EmployeeId == pageOwner));
        var secondPage = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { SkipCount = 1, MaxResultCount = 1 });
        secondPage.Items.Select(i => i.EmployeeId).Distinct().Single().ShouldNotBe(pageOwner);
        var beyond = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { SkipCount = 5, MaxResultCount = 10 });
        beyond.Items.ShouldBeEmpty();
        beyond.TotalCount.ShouldBe(2);

        var day1 = all.Items.Single(i => i.EmployeeId == a && i.Date == new DateOnly(2025, 12, 1));
        day1.PunchCount.ShouldBe(2);
        day1.FirstCheckInUtc.ShouldBe(new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        day1.LastCheckOutUtc.ShouldBe(new DateTime(2025, 12, 1, 9, 30, 0, DateTimeKind.Utc));
        day1.PlannedStartUtc.ShouldNotBeNull();
        day1.WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        day1.DepartmentName.ShouldBe("研发中心/平台组");
        day1.DecidedBy.ShouldBe(ScheduleDecidedBy.Pattern);
        // 全局取证要分得出哪天是例外排班定的，否则会把例外排班上班的周日当成日历问题
        all.Items.Single(i => i.EmployeeId == a && i.Date == sunday).DecidedBy.ShouldBe(ScheduleDecidedBy.EmployeeOverride);
        all.Items.Single(i => i.EmployeeId == a && i.Date == new DateOnly(2025, 12, 2)).LateMinutes.ShouldBe(10);

        var absent = all.Items.First(i => i.EmployeeId == b && i.Kind == DayKind.ScheduledWorkday);
        absent.AbsentMinutes.ShouldBe(absent.ScheduledMinutes);
        absent.PunchCount.ShouldBe(0); absent.FirstCheckInUtc.ShouldBeNull();

        // A 在研发中心/平台组（DepartmentChild），B 在研发中心（DepartmentRoot），各在自己的组；各筛选条件与部门取交集
        var rootOnly = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = false, MaxResultCount = 100 });
        rootOnly.Items.Select(i => i.EmployeeId).Distinct().ShouldBe(new[] { b });
        (await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, MaxResultCount = 100 })).TotalCount.ShouldBe(2);
        var onlyA = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { EmployeeIds = { a }, MaxResultCount = 100 });
        onlyA.TotalCount.ShouldBe(1); onlyA.Items.Select(i => i.EmployeeId).Distinct().Single().ShouldBe(a);
        (await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { AttendanceGroupId = groupA, DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = false, MaxResultCount = 100 }))
            .TotalCount.ShouldBe(0);
        var groupAWithChildren = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { AttendanceGroupId = groupA, DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, MaxResultCount = 100 });
        groupAWithChildren.TotalCount.ShouldBe(1); groupAWithChildren.Items.ShouldAllBe(i => i.EmployeeId == a);
        (await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { AttendanceGroupId = groupB, DepartmentId = AttendanceTestData.DepartmentChildId, MaxResultCount = 100 }))
            .TotalCount.ShouldBe(0);
        var bothInChild = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { EmployeeIds = { a, b }, DepartmentId = AttendanceTestData.DepartmentChildId, MaxResultCount = 100 });
        bothInChild.TotalCount.ShouldBe(1); bothInChild.Items.ShouldAllBe(i => i.EmployeeId == a);
        (await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { EmployeeIds = { b }, DepartmentId = AttendanceTestData.DepartmentChildId, MaxResultCount = 100 }))
            .TotalCount.ShouldBe(0);
    }

    [Fact]
    public async Task Day_Facts_Carry_Each_Day_Settlement_Mode()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), settlementMode: SettlementMode.PresumedPresent);
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var facts = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { MaxResultCount = 100 });
        facts.Items.Where(i => i.EmployeeId == AttendanceTestData.EmployeeAId).ShouldAllBe(i => i.SettlementMode == SettlementMode.PresumedPresent);
        facts.Items.Where(i => i.EmployeeId == AttendanceTestData.EmployeeBId).ShouldAllBe(i => i.SettlementMode == SettlementMode.System);
    }

    /// <summary>弹性班晚到的一天：Planned 是 [最早可到, 最晚该走] 的外包络，Expected 才是据以判罚的区间；
    /// 迟到超过宽限之后整段折成旷工，折算前的分钟数只剩 ArrivalDelayMinutes 一处能看见。
    /// 这几个值不出到日 DTO 与取证，界面上就只剩「迟到 —、旷工 90 分」这种没人看得懂的组合。</summary>
    [Fact]
    public async Task Should_Expose_The_Expected_Window_And_The_Delay_Behind_A_Folded_Verdict()
    {
        var shifts = GetRequiredService<IShiftAppService>(); var groups = GetRequiredService<IAttendanceGroupAppService>(); var assignments = GetRequiredService<IEmployeeAssignmentAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "FLEX", Type = ShiftType.Flexible,
            RequiredPunchCount = 2, FlexInStart = TimeSpan.FromHours(8), FlexInEnd = TimeSpan.FromHours(9), WorkDurationMinutes = 480,
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = "G", MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            // 迟到宽限 60 分、步长 1：超过 60 分逐分钟折成旷工，正是要讲清楚的那条规则
            LateAbsenceGraceMinutes = 60, LateAbsenceStepMinutes = 1,
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        var a = AttendanceTestData.EmployeeAId; var date = new DateOnly(2025, 12, 1);
        await assignments.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = a, AttendanceGroupId = group.Id, EffectiveDate = date });
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { a }, From = date, To = new DateOnly(2025, 12, 31) });
        await PunchAsync(a, date, "10:30", "19:53");
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var day = (await _summaries.GetEmployeeAsync("2025-12", a)).Days.Single(d => d.Date == date);
        var seg = day.Segments.Single();
        seg.PlannedStartLocal.ShouldBe(new DateTime(2025, 12, 1, 8, 0, 0));
        seg.PlannedEndLocal.ShouldBe(new DateTime(2025, 12, 1, 18, 30, 0));
        seg.ExpectedStartLocal.ShouldBe(new DateTime(2025, 12, 1, 9, 0, 0));
        seg.ExpectedEndLocal.ShouldBe(new DateTime(2025, 12, 1, 18, 30, 0));
        seg.ArrivalDelayMinutes.ShouldBe(90);
        seg.LateMinutes.ShouldBe(0);
        seg.AbsentMinutes.ShouldBe(90);
        // 折算与否由后端按考勤组阶梯现算：前端从「记录为 0 而旷工大于 0」反推会在没折算的日子上误报
        seg.LateFoldedIntoAbsence.ShouldBeTrue();
        seg.EarlyLeaveFoldedIntoAbsence.ShouldBeFalse();

        // 取证按当天应到应走比，才不会把弹性区间内的到岗算成偏移
        var fact = (await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { EmployeeIds = { a }, MaxResultCount = 100 })).Items.Single(i => i.Date == date);
        fact.PlannedStartUtc.ShouldBe(new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        fact.ExpectedStartUtc.ShouldBe(DateTime.SpecifyKind(seg.ExpectedStartLocal.AddHours(-8), DateTimeKind.Utc));
        fact.ExpectedEndUtc.ShouldBe(DateTime.SpecifyKind(seg.ExpectedEndLocal.AddHours(-8), DateTimeKind.Utc));
    }

    [Fact]
    public async Task Day_Facts_Skip_In_Scope_Employees_Without_Calculated_Days()
    {
        // B 在研发中心范围内，但没有排班也就没有日结果
        var groupA = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var byDepartment = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { DepartmentId = AttendanceTestData.DepartmentRootId, MaxResultCount = 1 });
        byDepartment.TotalCount.ShouldBe(1);
        byDepartment.Items.ShouldNotBeEmpty();
        byDepartment.Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeAId);
        (await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { AttendanceGroupId = groupA, MaxResultCount = 1 })).TotalCount.ShouldBe(1);
        var onlyB = await _summaries.GetDayFactsAsync("2025-12", new GetPeriodDayFactsInput { EmployeeIds = { AttendanceTestData.EmployeeBId }, MaxResultCount = 1 });
        onlyB.TotalCount.ShouldBe(0); onlyB.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Employee_View_Lists_Only_The_Employment_Spans_That_Touch_The_Period()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periodsForSummary.GetListAsync(null, null);
        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(AttendanceTestData.EmployeeAId, includeDetails: true);
            e.CorrectHireDate(new DateOnly(2025, 1, 1)).Terminate(new DateOnly(2026, 1, 10)).Rehire(new DateOnly(2026, 1, 20));
            await employees.UpdateAsync(e);
        });

        var december = (await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId)).Employment.Spans;
        december.ShouldHaveSingleItem().LeaveDate.ShouldBe(new DateOnly(2026, 1, 10));

        var january = (await _summaries.GetEmployeeAsync("2026-01", AttendanceTestData.EmployeeAId)).Employment.Spans;
        january.Count.ShouldBe(2);
        january[1].HireDate.ShouldBe(new DateOnly(2026, 1, 20));
    }

    [Fact]
    public async Task Manual_Settlement_Employee_Live_View_Is_Marked_Manual_With_No_Days()
    {
        var groups = GetRequiredService<IAttendanceGroupAppService>();
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periodsForSummary.GetListAsync(null, null);   // 派生出 2025-12 周期

        var dto = await groups.GetAsync(groupId);
        await groups.UpdateAsync(groupId, new CreateUpdateAttendanceGroupDto
        {
            Code = dto.Code, Name = dto.Name, WorkPattern = dto.WorkPattern, HolidayCalendarCode = dto.HolidayCalendarCode,
            MonthlyOvertimeCapMinutes = dto.MonthlyOvertimeCapMinutes, MakeupDeadlineHours = dto.MakeupDeadlineHours, GenerateIssues = dto.GenerateIssues,
            SettlementMode = SettlementMode.Manual,
            LateAbsenceGraceMinutes = dto.LateAbsenceGraceMinutes, LateAbsenceStepMinutes = dto.LateAbsenceStepMinutes,
            EarlyLeaveAbsenceGraceMinutes = dto.EarlyLeaveAbsenceGraceMinutes, EarlyLeaveAbsenceStepMinutes = dto.EarlyLeaveAbsenceStepMinutes,
            OvertimeRules = dto.OvertimeRules
        });

        // 未汇总/未封账的 Open 周期：单人视图现算，人工核算的人应标记出来且不带日行
        var view = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        view.Summary.SettlementMode.ShouldBe(SettlementMode.Manual);
        view.Summary.ScheduledDays.ShouldBe(0);
        view.IsSnapshot.ShouldBeFalse();
        view.Days.ShouldBeEmpty();
    }

    [Fact]
    public async Task Open_Period_Live_Summary_Carries_The_Makeup_Count()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var day = new DateOnly(2025, 12, 1);
        await PunchAsync(AttendanceTestData.EmployeeAId, day, "08:00", "17:30");
        await WithUnitOfWorkAsync(() => GetRequiredService<IMakeupRequestRepository>().InsertAsync(
            new MakeupRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "MK-live", null)
                .SetDetails(day, PunchType.CheckIn, "上班-未打卡", day.ToDateTime(new TimeOnly(0, 0), DateTimeKind.Utc))));
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var view = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        view.IsSnapshot.ShouldBeFalse();
        view.Summary.MakeupCount.ShouldBe(1);
    }

    [Fact]
    public async Task Open_Period_Live_View_Carries_The_Overtime_And_How_It_Was_Counted()
    {
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:00", "20:15");
        var groups = GetRequiredService<IAttendanceGroupRepository>(); var shifts = GetRequiredService<IShiftRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var group = await groups.GetAsync(groupId);
            foreach (var shift in await shifts.GetListByIdsAsync(group.WorkPattern.ReferencedShiftIds))
                await shifts.UpdateAsync(shift.SetOvertimeStartTime(new TimeSpan(18, 15, 0)));
            await groups.UpdateAsync(group.SetOvertimeEnabled(true));
        });
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var view = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        view.IsSnapshot.ShouldBeFalse();
        view.Days.Sum(d => d.OvertimeMinutes).ShouldBeGreaterThan(0);
        view.Summary.OvertimeMinutes.ShouldBe(view.Days.Sum(d => d.OvertimeMinutes));
        // 加班来历落库读回，时段按租户本地时刻给出
        var detail = view.Days.Single(d => d.Date == new DateOnly(2025, 12, 1)).OvertimeDetail!;
        detail.Spans.Single().StartLocal.ShouldBe(new DateTime(2025, 12, 1, 18, 15, 0));
        detail.Spans.Single().EndLocal.ShouldBe(new DateTime(2025, 12, 1, 20, 15, 0));
        detail.MeasuredMinutes.ShouldBe(120);
    }

    [Fact]
    public async Task EmployeePeriodView_Lists_All_Requests_And_Makeups_Of_The_Period()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var day = new DateOnly(2025, 12, 20);
        await WithUnitOfWorkAsync(async () =>
        {
            var revoked = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "WC-REVOKED", null)
                .SetDetails(LeaveType.Sick, null, RequestGranularity.HalfDay, day, day, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);
            revoked.Revoke();
            await GetRequiredService<ILeaveRequestRepository>().InsertAsync(revoked);
            await GetRequiredService<IMakeupRequestRepository>().InsertAsync(new MakeupRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "MK-1202", null)
                .SetDetails(new DateOnly(2025, 12, 2), PunchType.CheckOut, "下班-未打卡", new DateTime(2025, 12, 2, 9, 30, 0, DateTimeKind.Utc)));
            // 配对要多取周期前后一天的补卡，但这两张不属于这个周期，不能列进「本月补卡」
            await GetRequiredService<IMakeupRequestRepository>().InsertAsync(new MakeupRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "MK-1130", null)
                .SetDetails(new DateOnly(2025, 11, 30), PunchType.CheckIn, "上班-未打卡", new DateTime(2025, 11, 30, 1, 0, 0, DateTimeKind.Utc)));
            await GetRequiredService<IMakeupRequestRepository>().InsertAsync(new MakeupRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "MK-0101", null)
                .SetDetails(new DateOnly(2026, 1, 1), PunchType.CheckIn, "上班-未打卡", new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc)));
        });
        await _periodsForSummary.GetListAsync(null, null);

        var view = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);

        var request = view.Requests.ShouldHaveSingleItem();
        (request.ExternalRecordId, request.Status).ShouldBe(("WC-REVOKED", ImportedRequestStatus.Revoked));
        var makeup = view.Makeups.ShouldHaveSingleItem();
        (makeup.ExternalRecordId, makeup.PunchType).ShouldBe(("MK-1202", PunchType.CheckOut));
    }

    private async Task SeedMonthWithPersonalLeavePolicyAsync()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 31) });
        await GetRequiredService<IRequestPolicyAppService>().CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal });
    }

    [Fact]
    public async Task EmployeePeriodView_Returns_Applied_Requests_Per_Day_Whose_Effective_Days_Match_The_Report()
    {
        await SeedMonthWithPersonalLeavePolicyAsync();
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        var spanId = Guid.NewGuid(); var halfId = Guid.NewGuid(); var fullId = Guid.NewGuid(); var morningId = Guid.NewGuid(); var afternoonId = Guid.NewGuid();
        var spanFrom = new DateOnly(2025, 12, 1); var spanTo = new DateOnly(2025, 12, 2);
        var halfDay = new DateOnly(2025, 12, 4); var fullDay = new DateOnly(2025, 12, 5); var hourlyDay = new DateOnly(2025, 12, 8);
        DateTime At(int hour) => LocalTime.ToUtc(hourlyDay.ToDateTime(new TimeOnly(hour, 0)), tz);
        await WithUnitOfWorkAsync(async () =>
        {
            var leaves = GetRequiredService<ILeaveRequestRepository>();
            await leaves.InsertAsync(new LeaveRequest(spanId, null, AttendanceTestData.EmployeeAId, "WC-SPAN", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, spanFrom, spanTo, DayPart.Afternoon, DayPart.Morning, null, null, "1天", 1m, DurationUnit.Days));
            await leaves.InsertAsync(new LeaveRequest(halfId, null, AttendanceTestData.EmployeeAId, "WC-HALF", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, halfDay, halfDay, DayPart.Morning, DayPart.Morning, null, null, "0.5天", 0.5m, DurationUnit.Days));
            await leaves.InsertAsync(new LeaveRequest(fullId, null, AttendanceTestData.EmployeeAId, "WC-FULL", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, fullDay, fullDay, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days));
            await leaves.InsertAsync(new LeaveRequest(morningId, null, AttendanceTestData.EmployeeAId, "WC-A", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, hourlyDay, hourlyDay, null, null, At(9), At(10), "1小时", 1m, DurationUnit.Hours));
            await leaves.InsertAsync(new LeaveRequest(afternoonId, null, AttendanceTestData.EmployeeAId, "WC-B", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, hourlyDay, hourlyDay, null, null, At(14), At(16), "2小时", 2m, DurationUnit.Hours));
        });
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _periodsForSummary.SummarizeAsync("2025-12");

        var view = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        var days = view.Days;

        // 跨两天的半天单：每天各一条，分钟与当天请假一致
        var first = days.Single(d => d.Date == spanFrom);
        var second = days.Single(d => d.Date == spanTo);
        var a = first.AppliedRequests.ShouldHaveSingleItem();
        (a.RequestId, a.Kind, a.LeaveType).ShouldBe((spanId, AppliedRequestKind.Leave, LeaveType.Personal));
        a.EffectiveMinutes.ShouldBe(first.LeaveMinutes);
        a.EffectiveMinutes.ShouldBeGreaterThan(0);
        var b = second.AppliedRequests.ShouldHaveSingleItem();
        b.RequestId.ShouldBe(spanId);
        b.EffectiveMinutes.ShouldBe(second.LeaveMinutes);
        days.Single(d => d.Date == new DateOnly(2025, 12, 3)).AppliedRequests.ShouldBeEmpty();
        var firstDetail = first.RequestDetails.ShouldHaveSingleItem();
        (firstDetail.StartPart, firstDetail.EndPart).ShouldBe((DayPart.Afternoon, DayPart.Morning));
        firstDetail.EffectiveMinutes.ShouldBe(first.LeaveMinutes);
        second.RequestDetails.ShouldHaveSingleItem().EffectiveMinutes.ShouldBe(second.LeaveMinutes);

        days.Single(d => d.Date == halfDay).AppliedRequests.Single().EffectiveDays.ShouldBe(0.5m);
        days.Single(d => d.Date == fullDay).AppliedRequests.Single().EffectiveDays.ShouldBe(1m);

        // 同一天两张单各算各的
        var twice = days.Single(d => d.Date == hourlyDay);
        twice.AppliedRequests.Count.ShouldBe(2);
        twice.AppliedRequests.Single(r => r.RequestId == morningId).EffectiveMinutes.ShouldBe(60);
        twice.AppliedRequests.Single(r => r.RequestId == afternoonId).EffectiveMinutes.ShouldBe(120);
        twice.AppliedRequests.Sum(r => r.EffectiveMinutes).ShouldBe(twice.LeaveMinutes);

        Math.Round(days.SelectMany(d => d.AppliedRequests).Sum(r => r.EffectiveDays), 2).ShouldBe(view.Summary.LeaveDays);
    }

    [Fact]
    public async Task Should_Report_NotCalculated_Failed_And_Closed_Calculated_Reasons()
    {
        var shifts = GetRequiredService<IShiftAppService>(); var groups = GetRequiredService<IAttendanceGroupAppService>(); var assignments = GetRequiredService<IEmployeeAssignmentAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto { Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "S", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5) });
        Guid? s = shift.Id;
        var group = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = "G", MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = s, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        await assignments.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = AttendanceTestData.EmployeeAId, AttendanceGroupId = group.Id, EffectiveDate = new DateOnly(2025, 12, 1) });
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 31) });
        await _periodsForSummary.GetListAsync(null, null);   // 派生出 2025-12 周期，不触发重算

        var recalc = GetRequiredService<IRecalculationAppService>();
        await recalc.StartAsync(new StartRecalculationInput { From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 5), EmployeeIds = new() { AttendanceTestData.EmployeeAId } });
        // 应用服务会拒绝删除仍被排班引用的班次，这里直接走仓储造出「班次不存在」
        await WithUnitOfWorkAsync(() => GetRequiredService<IShiftRepository>().DeleteAsync(shift.Id));
        await recalc.StartAsync(new StartRecalculationInput { From = new DateOnly(2025, 12, 8), To = new DateOnly(2025, 12, 8), EmployeeIds = new() { AttendanceTestData.EmployeeAId } });

        var open = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        open.Days.Single(d => d.Date == new DateOnly(2025, 12, 1)).CalculatedReason.ShouldBe(CalculatedReason.Calculated);
        open.Days.Single(d => d.Date == new DateOnly(2025, 12, 8)).CalculatedReason.ShouldBe(CalculatedReason.Failed);
        open.Days.Single(d => d.Date == new DateOnly(2025, 12, 10)).CalculatedReason.ShouldBe(CalculatedReason.NotCalculated);

        // 打卡只导到 12/9：之后没有结果的日子说清楚是缺打卡数据，而不是「还没重算」
        await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().InsertAsync(
            new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "punch.xlsx", dryRun: false).Complete(1, 1, 0, 0, 0, 0, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 9)), autoSave: true));
        var beyond = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        beyond.Days.Single(d => d.Date == new DateOnly(2025, 12, 10)).CalculatedReason.ShouldBe(CalculatedReason.NoPunchData);
        beyond.Days.Single(d => d.Date == new DateOnly(2025, 12, 1)).CalculatedReason.ShouldBe(CalculatedReason.Calculated);

        // 周期已结束，封账后没有 AttendanceDay 的日一律显示 Closed
        await _periodsForSummary.CloseAsync("2025-12");
        var closed = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId);
        closed.Days.Single(d => d.Date == new DateOnly(2025, 12, 10)).CalculatedReason.ShouldBe(CalculatedReason.Closed);
    }

    [Fact]
    public async Task Should_Filter_The_Month_Report_Down_To_People_With_Open_Issues()
    {
        // A 整月打齐卡（异常日 0），B 一天没打（23 天旷工）——月报默认把 A 这样的人也列出来，HR 要的只有 B
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        for (var date = new DateOnly(2025, 12, 1); date <= new DateOnly(2025, 12, 31); date = date.AddDays(1))
            if (date.DayOfWeek != DayOfWeek.Saturday && date.DayOfWeek != DayOfWeek.Sunday)
                await PunchAsync(AttendanceTestData.EmployeeAId, date, "08:00", "17:30");
        await _periodsForSummary.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _periodsForSummary.SummarizeAsync("2025-12");

        (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { MaxResultCount = 50 })).TotalCount.ShouldBe(2);

        var withIssues = await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { OnlyWithIssues = true, MaxResultCount = 50 });
        withIssues.TotalCount.ShouldBe(1); withIssues.Items.Single().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
        (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { OnlyUnreviewed = true, MaxResultCount = 50 }))
            .Items.Select(i => i.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeBId });

        // 整月逐日豁免迟到：B 的 23 天仍是异常日（旷工还在），但每一天都有生效纠正，不再算未复核
        await GetRequiredService<ICorrectionAppService>().CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = AttendanceTestData.EmployeeBId, Kind = CorrectionKind.ExcuseDay,
            DateFrom = new DateOnly(2025, 12, 1), DateTo = new DateOnly(2025, 12, 31),
            ExcusedFlags = AttendanceIssueFlags.Late, Reason = "考勤机整月故障，已与部门确认"
        });

        (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { OnlyUnreviewed = true, MaxResultCount = 50 })).TotalCount.ShouldBe(0);
        (await _summaries.GetListAsync("2025-12", new GetPeriodSummaryListInput { OnlyWithIssues = true, MaxResultCount = 50 })).TotalCount.ShouldBe(1);
    }

    private async Task ImportHrRosterMonthAsync(DateOnly month)
    {
        var manager = GetRequiredService<ImportBatchManager>();
        var batch = manager.Create(ImportKind.HrRoster, "hr-roster.xlsx", dryRun: false);
        manager.Record(batch, Array.Empty<ImportOutcome>(), month, month.AddMonths(1).AddDays(-1));
        await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().InsertAsync(batch, autoSave: true));
    }

    /// <summary>复核抽屉要逐日看清三方口径：企微规则名与其匹配到的组、花名册来源的分配、排班行实际生效的组与来源；
    /// 三者不一致时前端才分得清是企微口径错了、花名册没落地，还是分配本身就没走花名册。</summary>
    [Fact]
    public async Task Should_Show_WeCom_Roster_And_Assigned_Groups_For_A_Day()
    {
        var shifts = GetRequiredService<IShiftAppService>(); var groups = GetRequiredService<IAttendanceGroupAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto { Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "S", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5) });
        var overtimeRules = new System.Collections.Generic.List<OvertimeRuleDto> { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } };
        var groupA = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "GA-" + Guid.NewGuid().ToString("N")[..6], Name = "A组", MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = overtimeRules
        });
        var groupB = await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "GB-" + Guid.NewGuid().ToString("N")[..6], Name = "B组", MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = overtimeRules
        });

        // 花名册来源的分配指向 A 组：直接走仓储造出 Roster 分配，应用服务的创建接口只产出 Manual
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(
            new EmployeeAssignment(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, groupA.Id, new DateOnly(2025, 8, 1), null, AssignmentSource.Roster, null), autoSave: true));
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = new DateOnly(2025, 8, 1), To = new DateOnly(2025, 8, 31) });
        // 企微当天打卡导出归到 B 组这条规则，与实际生效的 A 组不一致
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(
            new RuleGroupMapping(Guid.NewGuid(), null, "B组", groupB.Id, new DateOnly(2025, 1, 1), null), autoSave: true));
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRuleSpanRepository>().InsertAsync(
            new EmployeeRuleSpan(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "B组", new DateOnly(2025, 8, 1), new DateOnly(2025, 8, 31)), autoSave: true));
        await _periodsForSummary.GetListAsync(null, null);   // 派生出 2025-08 周期

        var view = await _summaries.GetEmployeeAsync("2025-08", AttendanceTestData.EmployeeAId);
        var day = view.Days.Single(d => d.Date == new DateOnly(2025, 8, 15));
        day.WeComRuleName.ShouldBe("B组");
        day.WeComRuleGroupId.ShouldBe(groupB.Id);
        day.RosterGroupId.ShouldBe(groupA.Id);
        day.RosterGroupName.ShouldBe("A组");
        day.AssignedGroupId.ShouldBe(groupA.Id);
        day.AssignedGroupName.ShouldBe("A组");
        day.AssignedSource.ShouldBe(AssignmentSource.Roster);
        day.RosterGroupUnmatched.ShouldBeFalse();
    }

    /// <summary>花名册在册却没落地成花名册分配，只有当月确实导过 HR 花名册才报「未匹配」——
    /// 否则「在册」这个判断本身没有依据，会把只是还没导入花名册的月份也当异常报出来。</summary>
    [Fact]
    public async Task Should_Flag_Roster_Group_Unmatched_Only_When_The_Month_Has_A_Hr_Roster_Batch()
    {
        var employees = GetRequiredService<IEmployeeRepository>();

        // 11 月导过 HR 花名册：在册但没有花名册分配、花名册写的组名系统里没有 → 未匹配
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 11, 1));
        await ImportHrRosterMonthAsync(new DateOnly(2025, 11, 1));
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            e.MarkOnRosterMonth(new DateOnly(2025, 11, 1)).SetRosterProfile("990101", null, null, null, "不存在的组");
            await employees.UpdateAsync(e);
        });
        await _periodsForSummary.GetListAsync(null, null);   // 派生出 2025-11 周期

        var nov = await _summaries.GetEmployeeAsync("2025-11", AttendanceTestData.EmployeeAId);
        var novDay = nov.Days.Single(d => d.Date == new DateOnly(2025, 11, 5));
        novDay.RosterGroupUnmatched.ShouldBeTrue();
        novDay.RosterGroupRawName.ShouldBe("不存在的组");

        // 12 月同样在册、组名不认识，但当月没有导过 HR 花名册 → 不判未匹配
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(AttendanceTestData.EmployeeBId);
            e.MarkOnRosterMonth(new DateOnly(2025, 12, 1)).SetRosterProfile("990102", null, null, null, "不存在的组");
            await employees.UpdateAsync(e);
        });
        await _periodsForSummary.GetListAsync(null, null);   // 派生出 2025-12 周期

        var dec = await _summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeBId);
        dec.Days.Single(d => d.Date == new DateOnly(2025, 12, 5)).RosterGroupUnmatched.ShouldBeFalse();
    }

    /// <summary>跨月周期（起始日非 1 号）里，「当月有没有导过花名册」要按日期所在的自然月分别判断，
    /// 不能整个周期共用一个判断——上个月没导过花名册，即使本月导过，上个月那几天也不该报未匹配。</summary>
    [Fact]
    public async Task Should_Judge_Roster_Batch_Coverage_Per_Calendar_Month_In_A_Cross_Month_Period()
    {
        var employees = GetRequiredService<IEmployeeRepository>();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.PeriodStartDay, "26");

        // 排班覆盖 9/26～10/25：跨自然月的一个结算周期
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 9, 26));
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = new DateOnly(2025, 9, 26), To = new DateOnly(2025, 10, 25) });
        // 只导过 10 月的 HR 花名册，9 月没有
        await ImportHrRosterMonthAsync(new DateOnly(2025, 10, 1));
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            e.MarkOnRosterMonth(new DateOnly(2025, 10, 1)).SetRosterProfile("990101", null, null, null, "不存在的组");
            await employees.UpdateAsync(e);
        });
        await _periodsForSummary.GetListAsync(null, null);   // 派生出跨月的 2025-10 周期

        var view = await _summaries.GetEmployeeAsync("2025-10", AttendanceTestData.EmployeeAId);
        view.Days.Single(d => d.Date == new DateOnly(2025, 9, 29)).RosterGroupUnmatched.ShouldBeFalse();
        view.Days.Single(d => d.Date == new DateOnly(2025, 10, 5)).RosterGroupUnmatched.ShouldBeTrue();
    }
}
