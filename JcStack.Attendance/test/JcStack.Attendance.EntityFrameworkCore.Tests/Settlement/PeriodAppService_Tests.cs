using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Content;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Security.Claims;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class PeriodAppService_Tests : PeriodTestBase
{
    private readonly IPeriodAppService _periods;

    public PeriodAppService_Tests() { _periods = GetRequiredService<IPeriodAppService>(); }

    [Fact]
    public async Task Should_List_Periods_And_Show_Workbench_Counts()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var list = await _periods.GetListAsync(null, null);
        list.Items.Select(p => p.Code).ShouldBe(new[] { "2025-12", "2026-01", "2026-02" });   // EnsurePeriods：最早排班在 2025-12（重算前先生成排班）

        var run = await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        (await GetRequiredService<IRecalculationAppService>().GetAsync(run.Id)).Status.ShouldBe(RecalculationRunStatus.Completed);
        var wb = await _periods.GetAsync("2025-12");
        wb.LastRunId.ShouldBe(run.Id); wb.LastRunStatus.ShouldBe(RecalculationRunStatus.Completed); wb.ScheduledWorkdays.ShouldBe(23); wb.UncalculatedDays.ShouldBe(0);
        wb.IssueDays.ShouldBe(23);
        wb.IssueTypeCounts[AttendanceIssueFlags.Absent].ShouldBe(1); wb.IssueTypeCounts[AttendanceIssueFlags.Late].ShouldBe(0);   // 整月无打卡 → 23 天全部旷工，按类型数的是人，只算 1 人
        wb.ScheduledEmployees.ShouldBe(1); wb.IssueEmployees.ShouldBe(1);   // 种子里只有员工 A 有排班，23 个异常日也全是他的
        wb.SetupIssues.GetValueOrDefault(SetupIssueType.NoAssignment).ShouldBe(1);   // 员工 B 在职却没有分配，巡检现在不再要求他先有打卡或申请才报

        var sum = await _periods.SummarizeAsync("2025-12");
        sum.Employees.ShouldBe(1); (await _periods.GetAsync("2025-12")).SummarizedEmployees.ShouldBe(1);
        var closed = await _periods.CloseAsync("2025-12"); closed.Employees.ShouldBe(1);
        (await _periods.GetAsync("2025-12")).Status.ShouldBe(PeriodStatus.Closed);
        (await Should.ThrowAsync<BusinessException>(() => _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
        (await Should.ThrowAsync<BusinessException>(() => _periods.ReopenAsync("2025-12", new ReopenPeriodInput { Reason = " " }))).Code.ShouldBe(AttendanceErrorCodes.PeriodReasonRequired);
        (await _periods.ReopenAsync("2025-12", new ReopenPeriodInput { Reason = "补数据" })).Status.ShouldBe(PeriodStatus.Reopened);
        (await Should.ThrowAsync<BusinessException>(() => _periods.GetAsync("2024-01"))).Code.ShouldBe(AttendanceErrorCodes.PeriodNotFound);
    }

    private Task ExcuseAbsenceAsync(Guid employeeId, DateOnly from, DateOnly to)
        => GetRequiredService<Correction.ICorrectionAppService>().CreateAsync(new Correction.CreateCorrectionInput
        {
            EmployeeId = employeeId, Kind = Correction.CorrectionKind.ExcuseDay, DateFrom = from, DateTo = to, ExcusedFlags = AttendanceIssueFlags.Absent, Reason = "已与部门确认"
        });

    [Fact]
    public async Task GetCloseReadinessAsync_Reports_Blockers_And_Unreviewed_Employees()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());   // 整月无打卡，两人每个工作日都是旷工
        await ExcuseAbsenceAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 30));   // A 只剩 12-31 未纠正

        var ready = await _periods.GetCloseReadinessAsync("2025-12");

        ready.CanClose.ShouldBeTrue(); ready.Blockers.ShouldBeEmpty();
        ready.UnreviewedEmployees.ShouldBe(2);
        ready.UncalculatedDays.ShouldBe(0);

        await ExcuseAbsenceAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 31), new DateOnly(2025, 12, 31));
        (await _periods.GetCloseReadinessAsync("2025-12")).UnreviewedEmployees.ShouldBe(1);   // 人数按员工去重，A 全部被纠正后只剩 B

        var notEnded = await _periods.GetCloseReadinessAsync("2026-01");   // 测试时钟 2026-01-15
        notEnded.CanClose.ShouldBeFalse();
        notEnded.Blockers[0].Kind.ShouldBe(PeriodCloseBlocker.NotEnded);
    }

    [Fact]
    public async Task Workbench_Excludes_Manual_Settlement_Groups_From_Uncalculated_Days()
    {
        // 人工组照排班但不写 AttendanceDay；未核算天数不该把这些永远不会有日行的排班算进去
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1), settlementMode: SettlementMode.Manual);

        var wb = await _periods.GetAsync("2025-12");

        wb.ScheduledEmployees.ShouldBe(2);
        wb.ScheduledWorkdays.ShouldBe(46);  // 2025-12 有 23 个工作日，两人各排满一整月
        wb.UncalculatedDays.ShouldBe(23);   // 人工组那 23 天不计入，只剩系统组员工的一整月
    }

    [Fact]
    public async Task Uncalculated_Days_Never_Goes_Negative_Before_The_Next_Recalculation()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        (await _periods.GetAsync("2025-12")).UncalculatedDays.ShouldBe(0);

        // 排班行消失（补了入职日期、分配被缩短、组停用）而日结果还在：旧口径拿两张表相减会减出负数
        await WithUnitOfWorkAsync(async () =>
        {
            var schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
            foreach (var row in await schedules.GetListAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31)))
                await schedules.DeleteAsync(row);
        });

        (await _periods.GetAsync("2025-12")).UncalculatedDays.ShouldBe(0);
    }

    private async Task<Guid> SeedApprovalBatchAsync(ImportKind kind, DateOnly dataFrom, DateOnly dataTo)
        => await WithUnitOfWorkAsync(async () =>
        {
            var manager = GetRequiredService<ImportBatchManager>();
            var batch = manager.Create(kind, "x.xlsx", dryRun: false).Complete(1, 1, 0, 0, 0, 0, dataFrom, dataTo);
            await GetRequiredService<IImportBatchRepository>().InsertAsync(batch);
            return batch.Id;
        });

    [Fact]
    public async Task Workbench_Reports_How_Far_Each_Import_Kind_Covers_The_Period()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var punch = await SeedApprovalBatchAsync(ImportKind.Punch, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 15));
        await SeedApprovalBatchAsync(ImportKind.Leave, new DateOnly(2025, 11, 20), new DateOnly(2026, 1, 10));
        var roster = await SeedApprovalBatchAsync(ImportKind.Roster, new DateOnly(2015, 3, 1), new DateOnly(2030, 1, 1));

        var coverage = (await _periods.GetAsync("2025-12")).ImportCoverage.ToDictionary(c => c.Kind);

        // 一线文员表只供对账，不算周期的数据齐备项
        coverage.Keys.ShouldBe(Enum.GetValues<ImportKind>().Where(k => k is not (ImportKind.FrontlineSheet or ImportKind.OvertimeMachine)), ignoreOrder: true);
        coverage[ImportKind.Punch].CoveredThrough.ShouldBe(new DateOnly(2025, 12, 15));   // 只导了上半月
        coverage[ImportKind.Punch].LastBatchId.ShouldBe(punch);
        coverage[ImportKind.Leave].CoveredFrom.ShouldBe(new DateOnly(2025, 12, 1));       // 越出周期的两端裁到周期边界
        coverage[ImportKind.Leave].CoveredThrough.ShouldBe(new DateOnly(2025, 12, 31));
        // 花名册的数据区间是入职离职日期，不是覆盖范围；只报「导过」不报覆盖到哪天
        coverage[ImportKind.Roster].LastBatchId.ShouldBe(roster);
        coverage[ImportKind.Roster].CoveredThrough.ShouldBeNull();
        // 一次都没导过的种类
        coverage[ImportKind.BusinessTrip].LastBatchId.ShouldBeNull();
        coverage[ImportKind.BusinessTrip].CoveredThrough.ShouldBeNull();
    }

    [Fact]
    public async Task Should_Show_Closer_And_Reopener_Names_On_Workbench()
    {
        // HR 在工作台要一眼看出是谁封的账、谁重开的；只给用户 id 还得再去身份管理里对
        await SeedSummarizedPeriodAsync();
        using (GetRequiredService<ICurrentPrincipalAccessor>().Change(CreateUserPrincipal(AttendanceTestData.CurrentUserId)))
        {
            await _periods.CloseAsync("2025-12");
            await _periods.ReopenAsync("2025-12", new ReopenPeriodInput { Reason = "补数据" });
        }

        var wb = await _periods.GetAsync("2025-12");
        wb.ClosedBy.ShouldBe(AttendanceTestData.CurrentUserId);
        wb.ClosedByName.ShouldBe(AttendanceTestData.CurrentUserName);
        wb.ReopenedByName.ShouldBe(AttendanceTestData.CurrentUserName);
    }

    private async Task SeedSummarizedPeriodAsync()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await _periods.SummarizeAsync("2025-12");
    }

    private static ClaimsPrincipal CreateUserPrincipal(Guid userId)
        => new(new ClaimsIdentity(new[] { new Claim(AbpClaimTypes.UserId, userId.ToString()) }, "Test"));

    [Fact]
    public async Task Should_Report_Setup_Issues_By_Type()
    {
        // A：只在 2025-12-01..12-10 有分配，之后断档；B：有打卡记录但无任何分配；C：分配指向的组已被删 → 无排班
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), expiry: new DateOnly(2025, 12, 10));
        var punches = GetRequiredService<IPunchRecordRepository>();
        await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, AttendanceTestData.EmployeeBId, new DateTime(2025, 12, 3, 0, 0, 0, DateTimeKind.Utc), PunchSource.WeCom, PunchKind.Normal, "lisi|2025-12-03 08:00", null, null)));
        var employees = GetRequiredService<IEmployeeRepository>();
        var c = new Employee(Guid.NewGuid(), null, "员工C");
        await WithUnitOfWorkAsync(() => employees.InsertAsync(c));
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRuleSpanRepository>().InsertAsync(
            new EmployeeRuleSpan(Guid.NewGuid(), null, c.Id, "未知规则X", new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31))));
        await SeedGroupAsync(c.Id, new DateOnly(2025, 12, 1), deleteGroup: true);
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var issues = (await _periods.GetSetupIssuesAsync("2025-12", new GetSetupIssueListInput())).Items;
        var noAssignment = issues.Single(i => i.EmployeeId == AttendanceTestData.EmployeeBId);
        noAssignment.Type.ShouldBe(SetupIssueType.NoAssignment);
        // 原因列不能留空：HR 看到人名与部门也得知道该去哪补
        noAssignment.ErrorCode.ShouldBe(AttendanceErrorCodes.SetupNoAssignment);
        var gap = issues.Single(i => i.EmployeeId == AttendanceTestData.EmployeeAId); gap.Type.ShouldBe(SetupIssueType.AssignmentGap); gap.GapFrom.ShouldBe(new DateOnly(2025, 12, 11)); gap.GapTo.ShouldBe(new DateOnly(2025, 12, 31));
        issues.Where(i => i.EmployeeId == c.Id).Select(i => i.Type).ShouldBe(new[] { SetupIssueType.UnknownRuleName, SetupIssueType.NoSchedule }, ignoreOrder: true);
        (await _periods.GetSetupIssuesAsync("2025-12", new GetSetupIssueListInput { Type = SetupIssueType.NoAssignment })).Items.ShouldHaveSingleItem();
        // 单人抽屉只取这个人的配置问题，别人的不能混进来
        (await _periods.GetSetupIssuesAsync("2025-12", new GetSetupIssueListInput { EmployeeId = c.Id })).Items.Select(i => i.Type).ShouldBe(new[] { SetupIssueType.UnknownRuleName, SetupIssueType.NoSchedule }, ignoreOrder: true);
        (await _periods.GetAsync("2025-12")).SetupIssues[SetupIssueType.NoSchedule].ShouldBe(1);
    }

    [Fact]
    public async Task Workbench_Reads_Counts_From_The_Inspection_Snapshot()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.GetListAsync(null, null);   // 周期由列表页按排班范围派生；先派生出来，工作台首访才是「有周期、无快照」

        // 首次打开还没有快照：计数全 0、时间为空，同时自举入队一次巡检（测试里作业同步执行）
        (await _periods.GetAsync("2025-12")).InspectedAtUtc.ShouldBeNull();
        var inspected = await _periods.GetAsync("2025-12");
        inspected.InspectedAtUtc.ShouldNotBeNull();
        var baseline = inspected.SetupIssues[SetupIssueType.NoAssignment];
        baseline.ShouldBe((await _periods.GetSetupIssuesAsync("2025-12", new GetSetupIssueListInput { Type = SetupIssueType.NoAssignment })).Items.Count);

        // 新员工在职却没有任何分配，明细页现算立刻能看到；工作台读快照，不重新巡检就不会变
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "new_hire");
        (await _periods.GetAsync("2025-12")).SetupIssues[SetupIssueType.NoAssignment].ShouldBe(baseline);
        (await _periods.GetSetupIssuesAsync("2025-12", new GetSetupIssueListInput { Type = SetupIssueType.NoAssignment })).Items.Count.ShouldBe(baseline + 1);

        await _periods.InspectAsync("2025-12");
        (await _periods.GetAsync("2025-12")).SetupIssues[SetupIssueType.NoAssignment].ShouldBe(baseline + 1);
    }

    [Fact]
    public async Task Workbench_Issue_Employees_Include_People_Who_Were_Only_Late()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.GetListAsync(null, null);
        var days = GetRequiredService<IAttendanceDayRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            await days.InsertAsync(IssueDay(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), AttendanceIssueFlags.Late | AttendanceIssueFlags.MissingCheckOut));
            await days.InsertAsync(IssueDay(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 2), AttendanceIssueFlags.Late));
            await days.InsertAsync(IssueDay(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1), AttendanceIssueFlags.Late));
        });

        await _periods.InspectAsync("2025-12");

        var wb = await _periods.GetAsync("2025-12");
        // 与核算异常列表同一口径：只迟到的人和天也算
        (wb.IssueEmployees, wb.IssueDays).ShouldBe((2, 3));
        wb.IssueTypeCounts[AttendanceIssueFlags.Late].ShouldBe(2);
    }

    private static AttendanceDay IssueDay(Guid employeeId, DateOnly date, AttendanceIssueFlags flags)
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, employeeId, date);
        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var segment = new SegmentOutcome(0, start, start.AddHours(9), start, start.AddHours(9), null, start.AddHours(9), 540, 0, 0, 0, 0, 0, flags);
        day.Apply(new DayResult(new DayFigures(540, 0, 0, 0, 0, 0, 0, 540, 2, flags), new[] { segment }, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>()),
            1, DayKind.ScheduledWorkday, null, null, null, null, start);
        return day;
    }

    [Fact]
    public async Task Bootstrap_Inspection_Is_Enqueued_Once_Per_Polling_Window()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.GetListAsync(null, null);
        (await _periods.GetAsync("2025-12")).InspectedAtUtc.ShouldBeNull();   // 首访自举入队（测试里作业同步执行，快照随即落库）

        // 抹掉快照模拟「巡检作业一直不出结果」：前端会继续按秒轮询，但短时标记还在，不该再入队
        var inspections = GetRequiredService<IPeriodInspectionRepository>();
        await WithUnitOfWorkAsync(async () => await inspections.DeleteAsync((await inspections.FindByCodeAsync("2025-12"))!));

        (await _periods.GetAsync("2025-12")).InspectedAtUtc.ShouldBeNull();
        // 若这次轮询又入了队，同步执行的作业会立刻补出快照，这条断言就会拿到非空
        (await _periods.GetAsync("2025-12")).InspectedAtUtc.ShouldBeNull();
    }

    [Fact]
    public async Task Regenerating_Schedules_And_Recalculating_Refresh_The_Inspection_Snapshot()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.GetListAsync(null, null);
        await _periods.GetAsync("2025-12");   // 首访自举出快照，下面的断言才是在读快照而不是读「还没巡检」
        var before = await _periods.GetAsync("2025-12");
        before.InspectedAtUtc.ShouldNotBeNull();
        before.IssueDays.ShouldBe(0);   // 只有一天排班、没有核算结果
        var baseline = before.SetupIssues[SetupIssueType.NoAssignment];

        // 新员工在职却没有分配，快照要等下一次巡检才会体现
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "new_hire");
        (await _periods.GetAsync("2025-12")).SetupIssues[SetupIssueType.NoAssignment].ShouldBe(baseline);
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 5) });
        (await _periods.GetAsync("2025-12")).SetupIssues[SetupIssueType.NoAssignment].ShouldBe(baseline + 1);

        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        // 无打卡 → 全月工作日都缺卡；这条计数只可能来自 Run 完成后补跑的那次巡检
        (await _periods.GetAsync("2025-12")).IssueDays.ShouldBe(23);
    }

    [Fact]
    public async Task SetupIssueFinder_Leaves_No_Scanned_Rows_In_The_Change_Tracker()
    {
        // 全员一个月的排班与花名册有上万行，被跟踪的话请求结束时 UoW 要反复对它们做 DetectChanges
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());

        await WithUnitOfWorkAsync(async () =>
        {
            var db = (DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync();
            var period = await GetRequiredService<IAttendancePeriodRepository>().FindByCodeAsync("2025-12");
            await GetRequiredService<SetupIssueFinder>().FindAsync(period!, null, null);

            // 先确认巡检确实有排班行可读，否则「一行都没跟踪」什么也证明不了
            (await db.Set<EmployeeDaySchedule>().AsNoTracking().AnyAsync(s => s.EmployeeId == AttendanceTestData.EmployeeAId)).ShouldBeTrue();
            db.ChangeTracker.Entries<EmployeeDaySchedule>().ShouldBeEmpty();
            db.ChangeTracker.Entries<Employee>().ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task Workbench_Flags_Configuration_And_Import_Changes_After_The_Last_Run()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        var clean = await _periods.GetAsync("2025-12");
        clean.ConfigChangedSinceLastRun.ShouldBeFalse();
        clean.ImportedSinceLastRun.ShouldBeFalse();   // 尚无导入批次

        var shifts = GetRequiredService<IShiftRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var shift = (await shifts.GetPagedListAsync(null, 0, 1, null)).Single();
            await shifts.UpdateAsync(shift.SetLateTolerance(15));
        });
        await SeedApprovalBatchAsync(ImportKind.Leave, new DateOnly(2025, 12, 5), new DateOnly(2025, 12, 5));

        var wb = await _periods.GetAsync("2025-12");
        wb.ConfigChangedSinceLastRun.ShouldBeTrue();
        wb.ConfigChangedAtUtc.ShouldNotBeNull();
        wb.ImportedSinceLastRun.ShouldBeTrue();

        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        var again = await _periods.GetAsync("2025-12");
        again.ConfigChangedSinceLastRun.ShouldBeFalse();
        again.ImportedSinceLastRun.ShouldBeFalse();
    }

    [Fact]
    public async Task Employee_Sync_Recalculation_Does_Not_Hide_An_Import_That_Was_Never_Recalculated_Period_Wide()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await SeedApprovalBatchAsync(ImportKind.Leave, new DateOnly(2025, 12, 5), new DateOnly(2025, 12, 5));
        (await _periods.GetAsync("2025-12")).ImportedSinceLastRun.ShouldBeTrue();

        // 之后只给 A 一个人同步重算：它不是周期级重算，不能让「导入后未重算」的提示消失
        await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>()
            .StartAsync(new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 5), new[] { AttendanceTestData.EmployeeAId }, fromEmployeeSync: true));

        (await _periods.GetAsync("2025-12")).ImportedSinceLastRun.ShouldBeTrue();
    }

    [Fact]
    public async Task Workbench_Reports_Punches_Skipped_For_Accounts_Missing_From_The_Roster_But_Not_Ignored_Ones()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        await WithUnitOfWorkAsync(() => GetRequiredService<IUnboundAccountRepository>().InsertAsync(
            new UnboundAccount(Guid.NewGuid(), null, "u9", new[] { "员工九" }, new DateOnly(2026, 8, 3), new DateOnly(2026, 8, 3), UnboundAccountReason.NotInRoster).Ignore(), autoSave: true));
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period));
        var day = new DateOnly(2026, 8, 3);
        var parsed = new PunchParseResult(
            new List<PunchRow>
            {
                new(1, "u001", "u001", "公司/组A", "考勤组1", "上班打卡", day, TimeSpan.FromHours(8), false, "正常"),
                new(2, "u9", "员工九", "公司/组A", "考勤组1", "上班打卡", day, TimeSpan.FromHours(9), false, "正常"),
                new(3, "u77", "员工七七", "公司/组A", "考勤组1", "上班打卡", day, TimeSpan.FromHours(9), false, "正常")
            },
            Array.Empty<ImportRowError>(), Array.Empty<PunchSnapshotRow>(), DeclaredUtcOffsetHours: null);

        await GetRequiredService<AttendanceImportPipeline>().RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, parsed));

        var coverage = (await _periods.GetAsync("2026-08")).ImportCoverage.Single(c => c.Kind == ImportKind.Punch);
        coverage.LastBatchId.ShouldNotBeNull();
        coverage.SkippedNotInRoster.ShouldBe(1);   // 只算 u77，HR 已忽略的 u9 不算
    }

    [Fact]
    public async Task A_Legacy_Leaver_Without_A_Leave_Date_Is_Reported_But_A_Dated_Leaver_Is_Not()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "legacy", "dated");
        var employees = GetRequiredService<IEmployeeRepository>();
        var legacy = (await WithUnitOfWorkAsync(() => employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, new[] { "legacy" }))).Single().Id;
        await MarkLeftWithoutLeaveDateAsync(legacy);
        await WithUnitOfWorkAsync(async () =>
        {
            var dated = (await employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, new[] { "dated" })).Single();
            await employees.UpdateAsync(dated.Terminate(new DateOnly(2026, 7, 31)));
        });
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period));

        var scan = await WithUnitOfWorkAsync(() => GetRequiredService<SetupIssueFinder>().FindAsync(period, null, null));

        var issue = scan.Items.Where(i => i.Type == SetupIssueType.LeftWithoutLeaveDate).ShouldHaveSingleItem();
        issue.EmployeeName.ShouldBe("legacy");
        issue.WeComAccount.ShouldBe("legacy");
        issue.ErrorCode.ShouldBe(AttendanceErrorCodes.SetupLeftWithoutLeaveDate);
        scan.Items.ShouldNotContain(i => i.EmployeeName == "dated");
    }
}
