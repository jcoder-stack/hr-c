using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class IssueAppService_Tests : RecalculationTestBase
{
    private readonly IIssueAppService _issues;
    private readonly IRecalculationAppService _recalc;
    private static readonly DateOnly From = new(2026, 1, 5), To = new(2026, 1, 9);

    public IssueAppService_Tests() { _issues = GetRequiredService<IIssueAppService>(); _recalc = GetRequiredService<IRecalculationAppService>(); }

    [Fact]
    public async Task Should_List_Issues_With_Open_Or_Expired_Status_And_Filter_By_Group_And_Employee()
    {
        // A：补卡时限 72h → 1 月 9 日窗口结束 + 72h 早于测试时钟 01-15 → Expired；B：720h → Open
        var groupA = await SeedGroupAsync(AttendanceTestData.EmployeeAId, 72);
        var groupB = await SeedGroupAsync(AttendanceTestData.EmployeeBId, 720);
        await _recalc.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId } });

        var all = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, MaxResultCount = 50 });
        all.TotalCount.ShouldBe(10);
        all.Items.Where(i => i.EmployeeId == AttendanceTestData.EmployeeAId).ShouldAllBe(i => i.Status == IssueStatus.Expired);
        all.Items.Where(i => i.EmployeeId == AttendanceTestData.EmployeeBId).ShouldAllBe(i => i.Status == IssueStatus.Open);
        all.Items.First().EmployeeName.ShouldNotBeNullOrEmpty();
        all.Items.Where(i => i.EmployeeId == AttendanceTestData.EmployeeAId).ShouldAllBe(i => i.WeComAccount == AttendanceTestData.EmployeeAWeComId);
        all.Items.Where(i => i.EmployeeId == AttendanceTestData.EmployeeBId).ShouldAllBe(i => i.WeComAccount == null);
        all.Items.First(i => i.EmployeeId == AttendanceTestData.EmployeeAId && i.Date == To).MakeupDeadlineUtc.ShouldBe(new DateTime(2026, 1, 12, 13, 30, 0, DateTimeKind.Utc));

        (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, AttendanceGroupId = groupA, MaxResultCount = 50 })).Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeAId);
        // 考勤组多选取并集，按日与按人同口径；单选参数与多选合并
        (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, AttendanceGroupIds = { groupA, groupB }, MaxResultCount = 50 })).TotalCount.ShouldBe(10);
        (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, AttendanceGroupId = groupA, AttendanceGroupIds = { groupB }, MaxResultCount = 50 })).TotalCount.ShouldBe(10);
        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, AttendanceGroupIds = { groupA, groupB }, MaxResultCount = 50 })).TotalCount.ShouldBe(2);
        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, AttendanceGroupIds = { groupA }, MaxResultCount = 50 })).Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeAId);
        (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, EmployeeId = AttendanceTestData.EmployeeBId, Status = IssueStatus.Expired, MaxResultCount = 50 })).Items.ShouldBeEmpty();
        (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Status = IssueStatus.Open, MaxResultCount = 50 })).Items.Count.ShouldBe(5);

        // 状态是现算的，过滤前的数据库计数会让「可补卡」翻出 10 条里只有 5 条命中的空页
        var page1 = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Status = IssueStatus.Open, SkipCount = 0, MaxResultCount = 2 });
        page1.TotalCount.ShouldBe(5);
        page1.Items.Count.ShouldBe(2);
        page1.Items.ShouldAllBe(i => i.Status == IssueStatus.Open);

        var page3 = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Status = IssueStatus.Open, SkipCount = 4, MaxResultCount = 2 });
        page3.TotalCount.ShouldBe(5);
        page3.Items.Count.ShouldBe(1);
        page3.Items.Single().Date.ShouldBe(To);
    }

    [Fact]
    public async Task Should_Filter_By_Department_Including_Sub_Departments()
    {
        // A 在 平台组（研发中心子部门），B 在 研发中心
        await SeedGroupAsync(AttendanceTestData.EmployeeAId); await SeedGroupAsync(AttendanceTestData.EmployeeBId);
        await _recalc.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId } });

        var child = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, DepartmentId = AttendanceTestData.DepartmentChildId, MaxResultCount = 50 });
        child.Items.ShouldNotBeEmpty(); child.Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeAId);

        var root = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, DepartmentId = AttendanceTestData.DepartmentRootId, IncludeSubDepartments = true, MaxResultCount = 50 });
        root.Items.Select(i => i.EmployeeId).Distinct().ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, ignoreOrder: true);

        // 多个部门取并集：不含下级时只有把两个部门都选上才同时命中 A、B
        var both = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, DepartmentIds = { AttendanceTestData.DepartmentChildId, AttendanceTestData.DepartmentRootId }, IncludeSubDepartments = false, MaxResultCount = 50 });
        both.Items.Select(i => i.EmployeeId).Distinct().ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId }, ignoreOrder: true);
        var byEmployee = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, DepartmentIds = { AttendanceTestData.DepartmentChildId, AttendanceTestData.DepartmentRootId }, IncludeSubDepartments = false, MaxResultCount = 50 });
        byEmployee.TotalCount.ShouldBe(2);

        // 关键字与部门范围取交集：根部门 + A 的姓名只剩 A；没人命中的关键字返回空而不是全量
        var keyword = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, DepartmentId = AttendanceTestData.DepartmentRootId, Filter = AttendanceTestData.EmployeeAName, MaxResultCount = 50 });
        keyword.Items.ShouldNotBeEmpty(); keyword.Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeAId);
        (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Filter = "没有这个人", MaxResultCount = 50 })).TotalCount.ShouldBe(0);
    }

    [Fact]
    public async Task Should_Reject_Query_Range_Over_62_Days()
    {
        var from = new DateOnly(2026, 1, 1);
        (await Should.ThrowAsync<BusinessException>(() => _issues.GetListAsync(new GetIssueListInput { From = from, To = from.AddDays(62), MaxResultCount = 50 })))
            .Code.ShouldBe(AttendanceErrorCodes.IssueQueryRangeTooLarge);
        (await Should.ThrowAsync<BusinessException>(() => _issues.GetListAsync(new GetIssueListInput { From = from, To = from.AddDays(-1), MaxResultCount = 50 })))
            .Code.ShouldBe(AttendanceErrorCodes.IssueQueryRangeTooLarge);
    }

    /// <summary>A 的五天造出多种异常类型，B 整周无打卡全是旷工。</summary>
    private async Task SeedMixedIssuesAsync()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, 720);
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, 720);
        await PunchAsync(AttendanceTestData.EmployeeAId, From, "09:00");
        await PunchAsync(AttendanceTestData.EmployeeAId, From, "17:00");
        await PunchAsync(AttendanceTestData.EmployeeAId, From.AddDays(1), "08:00");
        await _recalc.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId } });
    }

    /// <summary>UTC = 本地 − 8h（Asia/Shanghai）。</summary>
    private async Task PunchAsync(Guid employeeId, DateOnly date, string localTime)
    {
        var parts = localTime.Split(':');
        var utc = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(int.Parse(parts[0]) * 60 + int.Parse(parts[1]) - 8 * 60);
        var punches = GetRequiredService<IPunchRecordRepository>();
        await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, utc, PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date:yyyy-MM-dd}|{localTime}", null, null)));
    }

    private Task<CorrectionDto> ExcuseAsync(Guid employeeId, DateOnly from, DateOnly to, AttendanceIssueFlags flags)
        => GetRequiredService<ICorrectionAppService>().CreateAsync(new CreateCorrectionInput
        {
            EmployeeId = employeeId, Kind = CorrectionKind.ExcuseDay, DateFrom = from, DateTo = to, ExcusedFlags = flags, Reason = "已与部门确认"
        });

    [Fact]
    public async Task By_Employee_Rolls_A_Persons_Days_Into_One_Row_Counted_Per_Type_And_Narrows_By_Issue_Type()
    {
        await SeedMixedIssuesAsync();

        var page = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, MaxResultCount = 50 });

        page.TotalCount.ShouldBe(2);
        page.Items.Select(i => i.EmployeeId).ShouldBeUnique();
        var a = page.Items.Single(i => i.EmployeeId == AttendanceTestData.EmployeeAId);
        a.EmployeeName.ShouldBe(AttendanceTestData.EmployeeAName);
        a.WeComAccount.ShouldBe(AttendanceTestData.EmployeeAWeComId);
        page.Items.Single(i => i.EmployeeId == AttendanceTestData.EmployeeBId).WeComAccount.ShouldBeNull();
        a.IssueDays.ShouldBe(5);
        a.LateDays.ShouldBe(1); a.EarlyLeaveDays.ShouldBe(1); a.MissingCheckOutDays.ShouldBe(1); a.MissingCheckInDays.ShouldBe(0); a.AbsentDays.ShouldBe(3);
        page.Items.Single(i => i.EmployeeId == AttendanceTestData.EmployeeBId).AbsentDays.ShouldBe(5);

        // 天数只是命中几天，时长是逐日分钟之和
        var daysOfA = (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, EmployeeId = AttendanceTestData.EmployeeAId, MaxResultCount = 50 })).Items;
        a.AbsentMinutes.ShouldBe(daysOfA.Sum(d => d.AbsentMinutes));
        a.LateMinutes.ShouldBe(daysOfA.Sum(d => d.LateMinutes));
        a.EarlyLeaveMinutes.ShouldBe(daysOfA.Sum(d => d.EarlyLeaveMinutes));
        a.AbsentMinutes.ShouldBeGreaterThan(0); a.LateMinutes.ShouldBeGreaterThan(0);

        var typed = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput
        { From = From, To = To, IssueTypes = { AttendanceIssueFlags.Late, AttendanceIssueFlags.MissingCheckOut }, MaxResultCount = 50 });
        typed.TotalCount.ShouldBe(1);
        var typedA = typed.Items.Single();
        typedA.EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        typedA.IssueDays.ShouldBe(2); typedA.AbsentDays.ShouldBe(0);   // 只数命中所选类型的那两天

        var byDay = await _issues.GetListAsync(new GetIssueListInput
        { From = From, To = To, IssueTypes = { AttendanceIssueFlags.Late, AttendanceIssueFlags.MissingCheckOut }, MaxResultCount = 50 });
        byDay.TotalCount.ShouldBe(2);
        byDay.Items.Select(i => i.Date).ShouldBe(new[] { From, From.AddDays(1) });

        (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, IssueTypes = { AttendanceIssueFlags.EarlyLeave }, MaxResultCount = 50 }))
            .Items.Single().Date.ShouldBe(From);
    }

    [Fact]
    public async Task By_Employee_Counts_Reviewed_Days_And_Puts_Unreviewed_People_First()
    {
        await SeedMixedIssuesAsync();
        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, MaxResultCount = 50 }))
            .Items.ShouldAllBe(i => i.ReviewedDays == 0);

        // 只豁免迟到：这天还剩早退，仍是异常日，但已经有人工处理过
        await ExcuseAsync(AttendanceTestData.EmployeeAId, From, To, AttendanceIssueFlags.Late);

        var page = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, MaxResultCount = 50 });
        var a = page.Items.Single(i => i.EmployeeId == AttendanceTestData.EmployeeAId);
        a.ReviewedDays.ShouldBe(5); a.UnreviewedDays.ShouldBe(0);
        page.Items.First().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);   // 未复核多的在前

        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Reviewed = false, MaxResultCount = 50 }))
            .Items.Select(i => i.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeBId });
        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Reviewed = true, MaxResultCount = 50 }))
            .Items.Select(i => i.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeAId });
    }

    private async Task InsertCorrectionAsync(Guid employeeId, DateOnly date, CorrectionPayload payload)
    {
        var corrections = GetRequiredService<ICorrectionRepository>();
        var correction = new AttendanceCorrection(Guid.NewGuid(), null, employeeId, date, date, payload, "已与部门确认");
        await WithUnitOfWorkAsync(() => corrections.InsertAsync(correction, autoSave: true));
    }

    private static readonly ConfirmPayload AnyConfirmation = new(AttendanceIssueFlags.Absent, 0, 0, 0);

    private async Task<IssueDto> DayIssueAsync(Guid employeeId, DateOnly date)
        => (await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, EmployeeId = employeeId, MaxResultCount = 50 })).Items.Single(i => i.Date == date);

    private async Task<EmployeeIssueSummaryDto> SummaryOfAsync(Guid employeeId, bool? reviewed = null)
        => (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Reviewed = reviewed, MaxResultCount = 50 })).Items.Single(i => i.EmployeeId == employeeId);

    [Fact]
    public async Task Review_Kind_Prefers_Corrected_And_Drives_The_Counts_And_The_Reviewed_Filter()
    {
        await SeedMixedIssuesAsync();
        // 直接落库生效记录：经由改变判定的纠正创建会按规则撤销确认
        await InsertCorrectionAsync(AttendanceTestData.EmployeeAId, From, AnyConfirmation);
        await InsertCorrectionAsync(AttendanceTestData.EmployeeAId, From, new ExcuseDayPayload(AttendanceIssueFlags.Late));
        await InsertCorrectionAsync(AttendanceTestData.EmployeeAId, From.AddDays(1), AnyConfirmation);
        await InsertCorrectionAsync(AttendanceTestData.EmployeeAId, From.AddDays(2), new ExcuseDayPayload(AttendanceIssueFlags.Absent));

        (await DayIssueAsync(AttendanceTestData.EmployeeAId, From)).ReviewKind.ShouldBe(ReviewKind.Corrected);
        var a = await SummaryOfAsync(AttendanceTestData.EmployeeAId);
        a.IssueDays.ShouldBe(5); a.ReviewedDays.ShouldBe(3); a.ConfirmedDays.ShouldBe(1); a.UnreviewedDays.ShouldBe(2);
        (await SummaryOfAsync(AttendanceTestData.EmployeeBId)).ConfirmedDays.ShouldBe(0);

        var unreviewed = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Reviewed = false, MaxResultCount = 50 });
        unreviewed.TotalCount.ShouldBe(7);
        unreviewed.Items.ShouldAllBe(i => !i.Reviewed && i.ReviewKind == ReviewKind.None);
        var reviewed = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Reviewed = true, MaxResultCount = 50 });
        reviewed.Items.Select(i => (i.Date, i.ReviewKind)).ShouldBe(new[] { (From, ReviewKind.Corrected), (From.AddDays(1), ReviewKind.Confirmed), (From.AddDays(2), ReviewKind.Corrected) }, ignoreOrder: true);
    }

    /// <summary>A 在 甲组、B 在 乙组，五天全旷工，用来验证两个视图的归属列与排序。</summary>
    private async Task SeedTwoGroupsAsync()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, 720, "甲组");
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, 720, "乙组");
        await _recalc.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId } });
    }

    [Fact]
    public async Task By_Day_Sorts_By_Department_Across_Pages_And_Carries_The_Owner_Columns()
    {
        await SeedTwoGroupsAsync();   // A 在 平台组，B 在 研发中心

        var first = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Sorting = "departmentName", SkipCount = 0, MaxResultCount = 5 });
        var second = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Sorting = "departmentName", SkipCount = 5, MaxResultCount = 5 });
        first.Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeAId && i.DepartmentName == "研发中心/平台组" && i.AttendanceGroupName == "甲组");
        second.Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeBId && i.DepartmentName == "研发中心" && i.AttendanceGroupName == "乙组");

        var desc = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Sorting = "departmentName desc", SkipCount = 0, MaxResultCount = 5 });
        desc.Items.ShouldAllBe(i => i.EmployeeId == AttendanceTestData.EmployeeBId);
    }

    [Fact]
    public async Task By_Employee_Sorts_By_Group_Name_Before_Paging_And_By_Department_Through_Sql()
    {
        await SeedTwoGroupsAsync();
        // 默认序是 A、B（未复核天数相同，按 EmployeeId 兜底）；按组名升序是 乙组(B)、甲组(A)，两者不同才看得出先排序还是先分页
        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, MaxResultCount = 50 }))
            .Items.Select(i => i.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId });

        var ordered = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Sorting = "attendanceGroupName", MaxResultCount = 50 });
        ordered.Items.Select(i => i.AttendanceGroupName).ShouldBe(new[] { "乙组", "甲组" });

        var secondPage = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Sorting = "attendanceGroupName", SkipCount = 1, MaxResultCount = 1 });
        secondPage.TotalCount.ShouldBe(2);
        secondPage.Items.Single().EmployeeId.ShouldBe(AttendanceTestData.EmployeeAId);
        secondPage.Items.Single().IssueDays.ShouldBe(5);

        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Sorting = "attendanceGroupName desc", SkipCount = 1, MaxResultCount = 1 }))
            .Items.Single().EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);

        // 部门名在员工表上，分组之后 join，排序走 SQL：研发中心（B）在 平台组（A）之后
        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Sorting = "departmentName desc", MaxResultCount = 50 }))
            .Items.Select(i => i.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeBId, AttendanceTestData.EmployeeAId });

        // 导航属性路径能拼出昂贵 join，非法表达式会让 Dynamic LINQ 抛异常；两者都必须回落而不是 500
        var byDay = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Sorting = "Day.Segments.Count desc", MaxResultCount = 50 });
        var byDayDefault = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, MaxResultCount = 50 });
        byDay.Items.Select(i => (i.Date, i.EmployeeId)).ShouldBe(byDayDefault.Items.Select(i => (i.Date, i.EmployeeId)));

        var byEmployee = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Sorting = "'; drop table", MaxResultCount = 50 });
        byEmployee.Items.Select(i => i.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId });
    }

    /// <summary>没有分配就排不出班，也就核算不出日结果；要造「有异常但没有组」的人只能直接落一行。</summary>
    private static AttendanceDay UngroupedIssueDay(Guid employeeId, DateOnly date)
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var segment = new SegmentOutcome(0, start, start.AddHours(9), start, start.AddHours(9), null, start.AddHours(9), 540, 0, 0, 0, 0, 0, AttendanceIssueFlags.Absent);
        day.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, AttendanceIssueFlags.Absent), new[] { segment }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, DayKind.ScheduledWorkday, null, null, null, null, start);
        return day;
    }

    [Fact]
    public async Task Sorting_By_Group_Name_Keeps_People_Without_A_Group_At_The_Same_End_In_Both_Directions()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, 720, "甲组");
        await _recalc.StartAsync(new StartRecalculationInput { From = From, To = To, EmployeeIds = new() { AttendanceTestData.EmployeeAId } });
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().InsertAsync(UngroupedIssueDay(AttendanceTestData.EmployeeBId, From)));

        var asc = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Sorting = "attendanceGroupName", MaxResultCount = 50 });
        asc.Items[0].EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
        asc.Items[0].AttendanceGroupName.ShouldBeNull();
        var desc = await _issues.GetListAsync(new GetIssueListInput { From = From, To = To, Sorting = "attendanceGroupName desc", MaxResultCount = 50 });
        desc.Items[^1].EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);

        var byEmployee = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Sorting = "attendanceGroupName", MaxResultCount = 50 });
        byEmployee.Items[0].EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
        byEmployee.Items[0].AttendanceGroupName.ShouldBeNull();
        (await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = From, To = To, Sorting = "attendanceGroupName desc", MaxResultCount = 50 }))
            .Items[^1].EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
    }

    [Fact]
    public async Task By_Employee_Shows_The_Same_Group_As_The_Monthly_Snapshot_When_The_Group_Changed_Mid_Month()
    {
        var periods = GetRequiredService<PeriodManager>();
        var january = (await WithUnitOfWorkAsync(() => periods.EnsurePeriodsAsync())).Single(p => p.Code == "2026-01");
        DateOnly from = january.DateFrom, to = january.DateTo;
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, 720, "上旬组", from, from.AddDays(9));
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, 720, "下旬组", from.AddDays(10), from.AddDays(24));
        await _recalc.StartAsync(new StartRecalculationInput { From = from, To = to, EmployeeIds = new() { AttendanceTestData.EmployeeAId } });
        await WithUnitOfWorkAsync(async () => await periods.SummarizeAsync(await periods.GetRequiredAsync("2026-01")));

        var byEmployee = await _issues.GetByEmployeeAsync(new GetEmployeeIssueListInput { From = from, To = to, MaxResultCount = 50 });
        var snapshot = (await WithUnitOfWorkAsync(async () => await GetRequiredService<IEmployeePeriodSummaryRepository>().GetListByPeriodAsync((await periods.GetRequiredAsync("2026-01")).Id)))
            .Single(s => s.EmployeeId == AttendanceTestData.EmployeeAId);

        // 下旬组覆盖 15 天，多于上旬组的 10 天；待办清单与月报必须给出同一个组
        byEmployee.Items.Single(i => i.EmployeeId == AttendanceTestData.EmployeeAId).AttendanceGroupName.ShouldBe("下旬组");
        snapshot.AttendanceGroupName.ShouldBe("下旬组");
    }
}
