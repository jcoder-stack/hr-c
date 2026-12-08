using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Guids;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

/// <summary>管线不经文件直接吃已解析的行，验证后续接企微 API 时这条路是通的。</summary>
public class AttendanceImportPipeline_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly AttendanceImportPipeline _pipeline;
    private readonly IPunchRecordRepository _punches;
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeRuleSpanRepository _ruleSpans;
    private readonly IEmployeeRuleObservationRepository _observations;
    private readonly IAssignmentRuleRepository _rules;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IShiftAppService _shifts;
    private readonly IAttendanceGroupAppService _groups;
    private readonly ReconcileAssignmentRulesJob _reconcileJob;
    private readonly IGuidGenerator _guidGenerator;
    private readonly IAttendanceGroupRepository _groupRepository;

    public AttendanceImportPipeline_Tests()
    {
        _pipeline = GetRequiredService<AttendanceImportPipeline>();
        _punches = GetRequiredService<IPunchRecordRepository>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _ruleSpans = GetRequiredService<IEmployeeRuleSpanRepository>();
        _observations = GetRequiredService<IEmployeeRuleObservationRepository>();
        _rules = GetRequiredService<IAssignmentRuleRepository>();
        _assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        _shifts = GetRequiredService<IShiftAppService>();
        _groups = GetRequiredService<IAttendanceGroupAppService>();
        _reconcileJob = GetRequiredService<ReconcileAssignmentRulesJob>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
        _groupRepository = GetRequiredService<IAttendanceGroupRepository>();
    }

    private Task<Guid> CreateGroupAsync(string name) => WithUnitOfWorkAsync(async () =>
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, name, name, WorkPattern.Weekly(Guid.NewGuid(), Array.Empty<DayOfWeek>()), Array.Empty<OvertimeRule>());
        await _groupRepository.InsertAsync(group);
        return group.Id;
    });

    private static readonly DateOnly Day1 = new(2026, 8, 3);
    private static readonly DateOnly Day2 = new(2026, 8, 4);

    private static PunchParseResult Parsed() => new(
        new List<PunchRow>
        {
            new(1, "u001", "员工一", "公司/组A", "考勤组1", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常"),
            new(2, "u001", "员工一", "公司/组A", "考勤组1", "下班打卡", Day2, TimeSpan.FromHours(18), false, "正常")
        },
        Array.Empty<ImportRowError>(),
        new List<PunchSnapshotRow>
        {
            new("u001", Day1, "考勤组1", null),
            new("u001", Day2, "考勤组1", null)
        },
        DeclaredUtcOffsetHours: null);

    private static ImportPayload Payload(bool dryRun) => new(ImportKind.Punch, "wecom-api:2026-08", dryRun, Parsed());

    [Fact]
    public async Task Should_Import_Parsed_Rows_Without_A_File()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");

        var batch = await _pipeline.RunAsync(Payload(dryRun: false));

        batch.Status.ShouldBe(ImportBatchStatus.Imported);
        batch.FileName.ShouldBe("wecom-api:2026-08");
        batch.DataFrom.ShouldBe(Day1); batch.DataTo.ShouldBe(Day2);
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(2);
        var employee = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u001"));
        (await WithUnitOfWorkAsync(() => _observations.GetListByEmployeesAsync(new[] { employee!.Id }))).Count.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _ruleSpans.GetListByEmployeeAsync(employee!.Id)))
            .Select(s => (s.RuleName, s.DateFrom, s.DateTo)).ShouldBe(new[] { ("考勤组1", Day1, Day2) });
    }

    [Fact]
    public async Task Should_Write_Nothing_But_The_Batch_When_DryRun()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");

        var batch = await _pipeline.RunAsync(Payload(dryRun: true));

        batch.DryRun.ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(0);
        (await WithUnitOfWorkAsync(() => _observations.GetListAsync())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Rule_Switch_Warning_Uses_Roster_Wording_When_The_Roster_Assignment_Wins()
    {
        // 花名册把 u001 放在 A 组，企微所属规则快照却是 B 组：真正生效的分配来自花名册，企微为准、该核对的是花名册，不是系统分配
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var employee = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u001"));
        var groupA = await CreateGroupAsync("考勤组A");
        var groupB = await CreateGroupAsync("考勤组B");
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>()
            .InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "考勤组B", groupB, new DateOnly(2026, 1, 1), null)));
        await WithUnitOfWorkAsync(() => _assignments.InsertAsync(
            new EmployeeAssignment(Guid.NewGuid(), null, employee!.Id, groupA, Day1, null, AssignmentSource.Roster, null), autoSave: true));

        var parsed = new PunchParseResult(
            new List<PunchRow> { new(1, "u001", "员工一", "公司/组A", "考勤组B", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常") },
            Array.Empty<ImportRowError>(),
            new List<PunchSnapshotRow> { new("u001", Day1, "考勤组B", null) },
            DeclaredUtcOffsetHours: null);

        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "wecom-api:2026-08", false, parsed));

        batch.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning
            && r.Message!.Contains("企微所属规则与花名册的考勤组不一致，以企微为准") && r.Message.Contains("u001"));
        batch.Rows.ShouldNotContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("企微所属规则与系统分配的考勤组不一致"));
    }

    /// <summary>企微规则分配在本批落库后才按快照重建，试运行更是不建：所属规则已登记对应的新人不算没分配，旧对应留下的企微规则分配也不拿来比。</summary>
    [Fact]
    public async Task Mapped_Rule_Snapshots_Count_As_Assigned_And_Are_Not_Compared_With_Stale_WeCom_Rule_Assignments()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002");
        var veteran = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u002"));
        var groupA = await CreateGroupAsync("考勤组A");
        var groupB = await CreateGroupAsync("考勤组B");
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>()
            .InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "考勤组B", groupB, new DateOnly(2026, 1, 1), null)));
        await WithUnitOfWorkAsync(() => _assignments.InsertAsync(
            new EmployeeAssignment(Guid.NewGuid(), null, veteran!.Id, groupA, Day1, null, AssignmentSource.WeComRule, null), autoSave: true));

        var parsed = new PunchParseResult(
            new List<PunchRow>
            {
                new(1, "u001", "员工一", "公司/组A", "考勤组B", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常"),
                new(2, "u002", "员工二", "公司/组A", "考勤组B", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常")
            },
            Array.Empty<ImportRowError>(),
            new List<PunchSnapshotRow> { new("u001", Day1, "考勤组B", null), new("u002", Day1, "考勤组B", null) },
            DeclaredUtcOffsetHours: null);

        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "wecom-api:2026-08", true, parsed));

        batch.Rows.ShouldNotContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("无考勤组分配"));
        batch.Rows.ShouldNotContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("考勤组不一致"));
    }

    private static PunchParseResult ParsedFor(string account, string name) => new(
        new List<PunchRow>
        {
            new(1, account, name, "公司/组A", "考勤组1", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常"),
            new(2, account, name, "公司/组A", "考勤组1", "下班打卡", Day2, TimeSpan.FromHours(18), false, "正常"),
            new(3, account, name, "公司/组A", "考勤组1", "上班打卡", Day2, null, false, "未打卡")
        },
        Array.Empty<ImportRowError>(),
        new List<PunchSnapshotRow> { new(account, Day1, "考勤组1", null) },
        DeclaredUtcOffsetHours: null);

    private static PunchParseResult ParsedWithRaw(string account, string status) => ParsedFor(account, "员工") with
    {
        RawRows = new List<WeComRawRow>
        {
            new(WeComRawSheet.Detail, 1, account, Day1, new[] { new WeComRawCell(null, "打卡设备", "手机"), new WeComRawCell(null, "打卡状态", status, WeComCellTone.Danger, "https://work.weixin.qq.com/a") }),
            new(WeComRawSheet.Summary, 1, account, Day1, new[] { new WeComRawCell("上班1", "打卡时间", "08:00"), new WeComRawCell("下班1", "打卡时间", null) })
        }
    };

    private Task<List<WeComRawPunchRow>> RawRowsAsync(string account)
        => WithUnitOfWorkAsync(() => GetRequiredService<IWeComRawPunchRowRepository>().GetListAsync(account, Day1, Day2));

    [Fact]
    public async Task Raw_Rows_Follow_The_Latest_File_And_Leave_With_Its_Batch()
    {
        // 账号还没绑定也要留原文，绑定后不用再导一次
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "dry.xlsx", true, ParsedWithRaw("u9", "正常")));
        (await RawRowsAsync("u9")).ShouldBeEmpty();

        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "first.xlsx", false, ParsedWithRaw("u9", "缺卡")));
        var latest = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "second.xlsx", false, ParsedWithRaw("u9", "正常")));

        var rows = await RawRowsAsync("u9");
        rows.Count.ShouldBe(2);
        rows.Single(r => r.Sheet == WeComRawSheet.Detail).Cells.Single(c => c.Name == "打卡状态").Value.ShouldBe("正常");
        // 读回：同名列靠分组分开，空单元格仍占一列
        rows.Single(r => r.Sheet == WeComRawSheet.Summary).Cells.ShouldBe(new[] { new WeComRawCell("上班1", "打卡时间", "08:00"), new WeComRawCell("下班1", "打卡时间", null) });

        await WithUnitOfWorkAsync(async () => await GetRequiredService<ImportBatchManager>().RollbackAsync(await GetRequiredService<IImportBatchRepository>().GetAsync(latest.Id)));
        (await RawRowsAsync("u9")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Employee_WeCom_Records_Show_Only_That_Persons_Rows_In_The_Period()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var employee = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u001"));
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "a.xlsx", false, ParsedWithRaw("u001", "正常")));
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "b.xlsx", false, ParsedWithRaw("u002", "缺卡")));
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(
            new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31)), autoSave: true));

        var view = await WithUnitOfWorkAsync(() => GetRequiredService<IPeriodSummaryAppService>().GetEmployeeWeComRecordsAsync("2026-08", employee!.Id));

        view.WeComAccount.ShouldBe("u001");
        var cells = view.Detail.Rows.ShouldHaveSingleItem().Cells;
        cells.Select(c => c.Value).ShouldBe(new[] { "手机", "正常" });
        cells[1].Tone.ShouldBe(WeComCellTone.Danger);
        cells[1].Link.ShouldBe("https://work.weixin.qq.com/a");
        view.Summary.Columns.Select(c => c.Group).ShouldBe(new[] { "上班1", "下班1" });
    }

    private Task<List<PendingAccountRow>> PendingRowsAsync(string account)
        => WithUnitOfWorkAsync(() => GetRequiredService<IPendingAccountRowRepository>().GetListByAccountAsync(account));

    private Task<Employee> SeedUnboundEmployeeAsync(string name)
        => WithUnitOfWorkAsync(() => _employees.InsertAsync(new Employee(_guidGenerator.Create(), null, name), autoSave: true));

    [Fact]
    public async Task Unknown_Account_Rows_Are_Skipped_And_Staged_With_The_Batch()
    {
        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, ParsedFor("u9", "员工九")));

        var staged = await PendingRowsAsync("u9");
        // 两条有卡的行 + 该账号的一条规则快照；没打卡的槽位不暂存
        staged.Count.ShouldBe(3);
        staged.ShouldAllBe(r => r.Kind == ImportKind.Punch && r.ImportBatchId == batch.Id);
        staged.Where(r => !PendingRowCodec.IsSnapshot(r.Payload)).Select(r => PendingRowCodec.DecodePunch(r.Payload).RowNo).OrderBy(n => n).ShouldBe(new[] { 1, 2 });
        staged.Single(r => PendingRowCodec.IsSnapshot(r.Payload)).DataDate.ShouldBe(Day1);
        batch.Skips.Single(s => s.Reason == ImportSkipReason.AccountNotBound).Count.ShouldBe(2);
        batch.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("1 个账号未绑定员工：u9") && r.Message.Contains("待绑定账号"));
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(0);
        (await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u9"))).ShouldBeNull();

        // 审批行按开始日期暂存
        var head = new ApprovalHead(2, "L-u8-1", "u8", "员工八", WeComApprovalStatus.Approved, null, null, null, null);
        var row = new LeaveRow(head, null, "事假", RequestGranularity.HalfDay, Day1, Day2, DayPart.Morning, DayPart.Afternoon, null, null, "2天", 2m, DurationUnit.Days);
        var leaveBatch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, "leave.xlsx", false, new ApprovalParseResult<LeaveRow>(new[] { row }, Array.Empty<ImportRowError>())));

        var leave = (await PendingRowsAsync("u8")).ShouldHaveSingleItem();
        leave.Kind.ShouldBe(ImportKind.Leave);
        leave.DataDate.ShouldBe(Day1);
        PendingRowCodec.DecodeApproval<LeaveRow>(leave.Payload).ShouldBe(row);
        leaveBatch.Skips.Single(s => s.Reason == ImportSkipReason.AccountNotBound).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Name_Match_Binds_Imports_And_Reports_In_The_Same_Run()
    {
        var employee = await SeedUnboundEmployeeAsync("员工一");

        var batch = await _pipeline.RunAsync(Payload(dryRun: false));

        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(2);
        var externalId = await WithUnitOfWorkAsync(async () =>
            (await _employees.GetAsync(employee.Id, includeDetails: true)).ExternalIds.Single(x => x.Provider == ExternalIdProvider.WeCom));
        externalId.Value.ShouldBe("u001");
        externalId.BindingSource.ShouldBe(ExternalIdBindingSource.AutoByName);
        (await PendingRowsAsync("u001")).ShouldBeEmpty();
        batch.Rows.ShouldNotContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("未绑定员工"));
        batch.Rows.Where(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("已按姓名自动绑定")).ShouldHaveSingleItem()
            .Message!.ShouldContain("1 个账号已按姓名自动绑定：u001");
    }

    private static PunchParseResult ParsedForWithRowNumbers(string account, string name, int rowNoOffset) => new(
        new List<PunchRow>
        {
            new(1 + rowNoOffset, account, name, "公司/组A", "考勤组1", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常"),
            new(2 + rowNoOffset, account, name, "公司/组A", "考勤组1", "下班打卡", Day2, TimeSpan.FromHours(18), false, "正常")
        },
        Array.Empty<ImportRowError>(),
        new List<PunchSnapshotRow> { new(account, Day1, "考勤组1", null) },
        DeclaredUtcOffsetHours: null);

    [Fact]
    public async Task Same_Punch_With_A_Different_Row_Number_Is_Not_Staged_Twice()
    {
        var first = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, ParsedFor("u9", "员工九")));
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch-v2.xlsx", false, ParsedForWithRowNumbers("u9", "员工九", 10)));

        var staged = await PendingRowsAsync("u9");
        staged.Count.ShouldBe(3);   // 2 条打卡 + 1 条快照；行号变了但打卡分钟与快照日期没变，不应该多存一份
        staged.ShouldAllBe(r => r.ImportBatchId == first.Id);
    }

    [Fact]
    public async Task Restaged_Approval_Updates_Its_Payload_And_Keeps_The_First_Batch()
    {
        var approvedHead = new ApprovalHead(2, "L-u9-1", "u9", "员工九", WeComApprovalStatus.Approved, null, null, null, null);
        var approvedRow = new LeaveRow(approvedHead, null, "事假", RequestGranularity.HalfDay, Day1, Day2, DayPart.Morning, DayPart.Afternoon, null, null, "2天", 2m, DurationUnit.Days);
        var first = await _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, "leave.xlsx", false,
            new ApprovalParseResult<LeaveRow>(new[] { approvedRow }, Array.Empty<ImportRowError>())));

        var revokedHead = new ApprovalHead(2, "L-u9-1", "u9", "员工九", WeComApprovalStatus.RevokedAfterApproval, null, null, null, null);
        var revokedRow = new LeaveRow(revokedHead, null, "事假", RequestGranularity.HalfDay, Day1, Day2, DayPart.Morning, DayPart.Afternoon, null, null, "2天", 2m, DurationUnit.Days);
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, "leave-v2.xlsx", false,
            new ApprovalParseResult<LeaveRow>(new[] { revokedRow }, Array.Empty<ImportRowError>())));

        var staged = (await PendingRowsAsync("u9")).ShouldHaveSingleItem();
        staged.ImportBatchId.ShouldBe(first.Id);
        PendingRowCodec.DecodeApproval<LeaveRow>(staged.Payload).Head.Status.ShouldBe(WeComApprovalStatus.RevokedAfterApproval);
    }

    [Fact]
    public async Task Dry_Run_Reports_Name_Bindings_But_Neither_Binds_Nor_Stages()
    {
        var employee = await SeedUnboundEmployeeAsync("员工一");

        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", true, ParsedFor("u9", "员工九")));
        var batch = await _pipeline.RunAsync(Payload(dryRun: true));

        var warning = batch.Rows.Where(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("将按姓名自动绑定")).ShouldHaveSingleItem();
        warning.Message!.ShouldContain("u001");
        batch.Rows.ShouldNotContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("未绑定员工"));
        (await PendingRowsAsync("u9")).ShouldBeEmpty();
        (await PendingRowsAsync("u001")).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(async () => (await _employees.GetAsync(employee.Id, includeDetails: true)).FindExternalId(ExternalIdProvider.WeCom))).ShouldBeNull();
        (await WithUnitOfWorkAsync(() => GetRequiredService<IUnboundAccountRepository>().FindByAccountAsync("u9"))).ShouldBeNull();
    }

    [Fact]
    public async Task Ignored_Account_Is_Not_Staged_And_Its_Rows_Are_Counted_As_Ignored_Not_As_Unbound()
    {
        await WithUnitOfWorkAsync(() => GetRequiredService<IUnboundAccountRepository>().InsertAsync(
            new UnboundAccount(_guidGenerator.Create(), null, "u9", new[] { "员工九" }, Day1, Day2, UnboundAccountReason.NotInRoster).Ignore(), autoSave: true));

        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, ParsedFor("u9", "员工九")));

        (await PendingRowsAsync("u9")).ShouldBeEmpty();
        batch.Rows.ShouldNotContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("未绑定员工"));
        batch.Skips.Single(s => s.Reason == ImportSkipReason.AccountIgnored).Count.ShouldBe(2);
        batch.Skips.ShouldNotContain(s => s.Reason == ImportSkipReason.AccountNotBound);
    }

    private static readonly DateOnly JuneDay = new(2026, 6, 10);
    private static readonly DateOnly JulyDay = new(2026, 7, 6);

    private static PunchParseResult PunchOn(string account, string name, DateOnly day) => new(
        new List<PunchRow> { new(1, account, name, "公司/组A", "考勤组1", "上班打卡", day, TimeSpan.FromHours(8), false, "正常") },
        Array.Empty<ImportRowError>(),
        new List<PunchSnapshotRow> { new(account, day, "考勤组1", null) },
        DeclaredUtcOffsetHours: null);

    private static LeaveRow LeaveOf(int rowNo, string externalId, string account, string name, DateOnly day)
        => new(new ApprovalHead(rowNo, externalId, account, name, WeComApprovalStatus.Approved, null, null, null, null),
            null, "事假", RequestGranularity.HalfDay, day, day, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);

    private Task<ImportBatch> ImportLeavesAsync(string fileName, params LeaveRow[] rows)
        => _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, fileName, false, new ApprovalParseResult<LeaveRow>(rows, Array.Empty<ImportRowError>())));

    [Fact]
    public async Task Auto_Binding_In_A_Later_Import_Replays_Rows_Staged_By_Earlier_Batches()
    {
        var junePunch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch-06.xlsx", false, PunchOn("u31", "员工三十一", JuneDay)));
        // 六月导出的审批里有一条七月的请假，七月的打卡文件里自然没有它
        var juneLeave = await ImportLeavesAsync("leave-06.xlsx", LeaveOf(2, "L-u31-1", "u31", "员工三十一", JulyDay));
        (await PendingRowsAsync("u31")).Count.ShouldBe(3);
        var employee = await SeedUnboundEmployeeAsync("员工三十一");

        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch-07.xlsx", false, PunchOn("u31", "员工三十一", JulyDay)));

        (await PendingRowsAsync("u31")).ShouldBeEmpty();
        var punches = await WithUnitOfWorkAsync(async () => (await _punches.GetListAsync()).Where(p => p.EmployeeId == employee.Id).ToList());
        punches.Count.ShouldBe(2);
        punches.ShouldContain(p => p.ImportBatchId == junePunch.Id);
        var leave = await WithUnitOfWorkAsync(async () => (await GetRequiredService<ILeaveRequestRepository>().GetListAsync()).Single(l => l.EmployeeId == employee.Id));
        leave.ImportBatchId.ShouldBe(juneLeave.Id);
    }

    [Fact]
    public async Task Reimporting_The_Same_Files_That_Now_Auto_Bind_Imports_Each_Record_Once()
    {
        var payload = new ImportPayload(ImportKind.Punch, "punch-07.xlsx", false, PunchOn("u701", "员工七零一", JulyDay));
        var leave = LeaveOf(2, "L-u702-1", "u702", "员工七零二", JulyDay);
        await _pipeline.RunAsync(payload);
        await ImportLeavesAsync("leave-07.xlsx", leave);
        (await PendingRowsAsync("u701")).ShouldNotBeEmpty();
        (await PendingRowsAsync("u702")).ShouldNotBeEmpty();
        var puncher = await SeedUnboundEmployeeAsync("员工七零一");
        var leaver = await SeedUnboundEmployeeAsync("员工七零二");

        await _pipeline.RunAsync(payload);
        await ImportLeavesAsync("leave-07.xlsx", leave);

        (await WithUnitOfWorkAsync(async () => (await _punches.GetListAsync()).Count(p => p.EmployeeId == puncher.Id))).ShouldBe(1);
        (await WithUnitOfWorkAsync(async () => (await GetRequiredService<ILeaveRequestRepository>().GetListAsync()).Count(l => l.EmployeeId == leaver.Id))).ShouldBe(1);
        (await PendingRowsAsync("u701")).ShouldBeEmpty();
        (await PendingRowsAsync("u702")).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u701")))!.Id.ShouldBe(puncher.Id);
        (await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u702")))!.Id.ShouldBe(leaver.Id);
    }

    [Fact]
    public async Task Reimport_After_Manual_Binding_Clears_Only_The_Staged_Rows_The_File_Contains()
    {
        await ImportLeavesAsync("leave-06.xlsx",
            LeaveOf(2, "L-u32-1", "u32", "员工三十二", JuneDay),
            LeaveOf(3, "L-u32-2", "u32", "员工三十二", JuneDay));
        var employee = await SeedUnboundEmployeeAsync("另一个名字");
        await WithUnitOfWorkAsync(async () =>
        {
            var e = await _employees.GetAsync(employee.Id, includeDetails: true);
            await GetRequiredService<EmployeeManager>().SetExternalIdAsync(e, ExternalIdProvider.WeCom, "u32");
            await _employees.UpdateAsync(e, autoSave: true);
        });

        // 同一区间的另一份导出只含第一条：第一条这次已入库，第二条不在文件里，暂存行要留着
        await ImportLeavesAsync("leave-06-v2.xlsx", LeaveOf(2, "L-u32-1", "u32", "员工三十二", JuneDay));

        var staged = (await PendingRowsAsync("u32")).ShouldHaveSingleItem();
        staged.DedupeKey.ShouldBe("a|L-u32-2");
    }

    [Fact]
    public async Task Unknown_Rule_Names_Are_Only_Reported_For_Accounts_In_The_Roster()
    {
        var skipped = await _pipeline.RunAsync(Payload(dryRun: true));
        skipped.Rows.ShouldNotContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("企微规则名在规则对应表里未登记"));

        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var imported = await _pipeline.RunAsync(Payload(dryRun: true));
        imported.Rows.ShouldContain(r => r.Outcome == ImportRowOutcome.Warning && r.Message!.Contains("1 人的企微规则名在规则对应表里未登记") && r.Message.Contains("u001"));
    }

    private async Task<Guid> SeedRuleOnPlatformTeamAsync(string code)
    {
        var shift = await _shifts.CreateAsync(new CreateUpdateShiftDto
        {
            Code = code + "-ST", Name = code, Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await _groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = code, Name = code,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Saturday, DayOfWeek.Sunday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1.5m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 2m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 3m }
            }
        });
        var today = await GetTodayAsync();
        await _rules.InsertAsync(AssignmentRule.ForDepartment(_guidGenerator.Create(), null, group.Id, AttendanceTestData.DepartmentChildId, false, today, null, priority: 0), autoSave: true);
        return group.Id;
    }

    [Fact]
    public async Task Reconcile_Job_Gives_The_New_Employee_The_Department_Rule_Assignment()
    {
        var groupId = await SeedRuleOnPlatformTeamAsync("IMP-RECON3");
        var newcomer = new Employee(_guidGenerator.Create(), null, "新同事")
            .SetDepartment(AttendanceTestData.DepartmentChildId, "平台组", _guidGenerator.Create);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(newcomer, autoSave: true));

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await _reconcileJob.ExecuteAsync(new ReconcileAssignmentRulesArgs(null, new List<Guid> { newcomer.Id }));

        (await WithUnitOfWorkAsync(() => _assignments.GetListByEmployeeAsync(newcomer.Id)))
            .ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(groupId);
        var regenerate = capture.Captured.OfType<RegenerateScheduleArgs>().ShouldHaveSingleItem();
        regenerate.EmployeeIds!.ShouldContain(newcomer.Id);
    }

    private static RosterParseResult RosterFixture()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("roster.xlsx"));
        return new WeComRosterFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public async Task Roster_Import_Enqueues_Rule_Reconciliation_For_New_Employees_Except_On_A_Dry_Run()
    {
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();

        await _pipeline.RunAsync(new ImportPayload(ImportKind.Roster, "roster.xlsx", true, RosterFixture()));
        capture.Captured.OfType<ReconcileAssignmentRulesArgs>().ShouldBeEmpty();

        await _pipeline.RunAsync(new ImportPayload(ImportKind.Roster, "roster.xlsx", false, RosterFixture()));

        var u001 = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u001"));
        capture.Captured.OfType<ReconcileAssignmentRulesArgs>().ShouldHaveSingleItem()
            .EmployeeIds.ShouldContain(u001!.Id);
    }

    [Fact]
    public async Task Roster_Reimport_Regenerates_From_The_New_Hire_Date_When_Rehired()
    {
        // 花名册给了晚于旧离职日的入职日期，是返聘：追加一段任职。离职日次日到新入职日之间两边都不在职，
        // 覆盖没有变化，重排从新入职日起
        var today = await GetTodayAsync();
        var oldLeaveDate = today.AddDays(-10);
        var rehired = new Employee(_guidGenerator.Create(), null, "旧名");
        rehired.AddOrUpdateExternalId(_guidGenerator.Create(), ExternalIdProvider.WeCom, "u002");
        rehired.CorrectHireDate(null).Terminate(oldLeaveDate);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(rehired, autoSave: true));
        var roster = new RosterParseResult([new RosterRow(3, "u002", "李二", null, null, today.AddDays(-5))], []);

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Roster, "roster.xlsx", false, roster));

        var args = capture.Captured.OfType<ApplyEmploymentChangeArgs>().ShouldHaveSingleItem();
        args.EmployeeIds.ShouldContain(rehired.Id);
        args.From.ShouldBe(today.AddDays(-5));
    }

    private static TagParseResult TagFixture()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("tag.xlsx"));
        return new WeComTagFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public async Task Tag_Import_Enqueues_Rule_Reconciliation_For_Members_Who_Joined()
    {
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Roster, "roster.xlsx", false, RosterFixture()));
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();

        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Tag, "tag.xlsx", false, TagFixture()));

        batch.CanRollback.ShouldBeFalse();
        var u001 = await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u001"));
        capture.Captured.OfType<ReconcileAssignmentRulesArgs>().ShouldHaveSingleItem().EmployeeIds.ShouldContain(u001!.Id);
    }

    private static HrRosterParseResult HrRoster(params HrRosterRow[] rows) => new(rows, Array.Empty<ImportRowError>());
    private static HrRosterRow HrRow(string archive, string name, string group, DateOnly? leave = null)
        => new(1, archive, name, "男", null, new[] { "中心A" }, null, null, group, new DateOnly(2025, 1, 1), leave);

    [Fact]
    public async Task Hr_Roster_Import_Records_The_Month_And_Writes_Roster_Assignments()
    {
        var group = await CreateGroupAsync("考勤组2");
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>()
            .InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "考勤组2", group, new DateOnly(2026, 1, 1), null)));
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();

        // 月份要落在重排地平线（测试固定"今天" 2026-01-15 起 3 个月）内，不然 ScheduleRegenerationRequester 认为这段未来太远，不会入队
        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.HrRoster, "hr-roster.xlsx", false,
            HrRoster(HrRow("900001", "张一", "考勤组2")), new DateOnly(2026, 3, 1)));

        batch.DataFrom.ShouldBe(new DateOnly(2026, 3, 1));
        batch.DataTo.ShouldBe(new DateOnly(2026, 3, 31));
        var employee = (await WithUnitOfWorkAsync(() => _employees.GetListAsync())).Single(e => e.ArchiveNo == "900001");
        (await WithUnitOfWorkAsync(() => _assignments.GetListByEmployeeAsync(employee.Id)))
            .ShouldHaveSingleItem().AttendanceGroupId.ShouldBe(group);
        capture.Captured.OfType<RegenerateScheduleArgs>().ShouldContain(a => a.EmployeeIds!.Contains(employee.Id));
    }

    [Fact]
    public async Task Hr_Roster_Import_Assigns_Waiting_Overtime_Machine_People_Except_Those_Hr_Cleared()
    {
        var people = GetRequiredService<OvertimeMachine.IOvertimeMachinePersonRepository>();
        var waiting = new OvertimeMachine.OvertimeMachinePerson(Guid.NewGuid(), null, "174", "张一");
        var cleared = new OvertimeMachine.OvertimeMachinePerson(Guid.NewGuid(), null, "175", "张二");
        cleared.AssignEmployee(null);
        await WithUnitOfWorkAsync(() => people.InsertManyAsync(new[] { waiting, cleared }));
        var month = new DateOnly(2026, 3, 1);
        var roster = HrRoster(HrRow("900001", "张一", "考勤组2"), HrRow("900002", "张二", "考勤组2"));

        await _pipeline.RunAsync(new ImportPayload(ImportKind.HrRoster, "hr-roster.xlsx", true, roster, month));
        (await WithUnitOfWorkAsync(() => people.GetListAsync(true))).ShouldBeEmpty();

        await _pipeline.RunAsync(new ImportPayload(ImportKind.HrRoster, "hr-roster.xlsx", false, roster, month));
        var employee = (await WithUnitOfWorkAsync(() => _employees.GetListAsync())).Single(e => e.ArchiveNo == "900001");
        var assigned = (await WithUnitOfWorkAsync(() => people.GetListAsync(true))).ShouldHaveSingleItem();
        (assigned.MachineNo, assigned.EmployeeId).ShouldBe(("174", (Guid?)employee.Id));
    }

    [Fact]
    public async Task Hr_Roster_Import_Without_A_Month_Is_Rejected()
    {
        var ex = await Should.ThrowAsync<BusinessException>(() => _pipeline.RunAsync(new ImportPayload(ImportKind.HrRoster, "hr-roster.xlsx", false, HrRoster())));
        ex.Code.ShouldBe(AttendanceErrorCodes.ImportMonthRequired);
    }

    private static PunchParseResult PunchFixture()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("punch.xlsx"));
        return new WeComPunchFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    [Fact]
    public async Task ApiPunches_WithoutRoster_Rejected()
    {
        TestHrRosterImportedGate.Enforce();
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");

        var ex = await Should.ThrowAsync<BusinessException>(() => _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "wecom-api:2026-08", false, Parsed(),
            Origin: ImportBatchOrigin.Sync, SyncRunId: Guid.NewGuid())));

        ex.Code.ShouldBe(AttendanceErrorCodes.ImportHrRosterMissing);
        (await WithUnitOfWorkAsync(() => _punches.GetCountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task CoveredRange_NoRows_BatchStillRecordsRange()
    {
        var from = new DateOnly(2026, 9, 1);
        var to = new DateOnly(2026, 9, 30);
        var employeeId = Guid.NewGuid();
        (DateOnly, DateOnly) covered = (from, to);

        var punch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "wecom-api:punch", false,
            new PunchParseResult(Array.Empty<PunchRow>(), Array.Empty<ImportRowError>(), Array.Empty<PunchSnapshotRow>(), null),
            Origin: ImportBatchOrigin.Sync, EmployeeId: employeeId, CoveredRange: covered));
        var leave = await _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, "wecom-api:leave", false,
            new ApprovalParseResult<LeaveRow>(Array.Empty<LeaveRow>(), Array.Empty<ImportRowError>()),
            Origin: ImportBatchOrigin.Sync, EmployeeId: employeeId, CoveredRange: covered));

        foreach (var batch in new[] { punch, leave })
        {
            batch.Status.ShouldBe(ImportBatchStatus.Imported);
            (batch.DataFrom, batch.DataTo).ShouldBe(((DateOnly?)from, (DateOnly?)to));
            batch.EmployeeId.ShouldBe(employeeId);
        }
    }

    [Fact]
    public async Task CoveredRange_RowsAllSkipped_BatchStillRecordsRange()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var noPunch = new PunchRow(1, "u001", "", null, null, "上班打卡", Day1, null, false, "未打卡", null, true);
        var from = new DateOnly(2026, 8, 1);
        var to = new DateOnly(2026, 8, 31);

        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "wecom-api:punch", false,
            new PunchParseResult(new[] { noPunch }, Array.Empty<ImportRowError>(), Array.Empty<PunchSnapshotRow>(), null),
            Origin: ImportBatchOrigin.Sync, CoveredRange: (from, to)));

        batch.Status.ShouldBe(ImportBatchStatus.Imported);
        (batch.Created, batch.Skipped).ShouldBe((0, 1));
        (batch.DataFrom, batch.DataTo).ShouldBe(((DateOnly?)from, (DateOnly?)to));
    }

    [Fact]
    public async Task Punch_Approval_And_Schedule_Imports_Are_Refused_Before_Writing_Until_Any_Hr_Roster_Is_Imported()
    {
        TestHrRosterImportedGate.Enforce();
        await SeedUnboundEmployeeAsync("员工七零三");

        var punch = await Should.ThrowAsync<BusinessException>(() => _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, PunchFixture())));
        var leave = await Should.ThrowAsync<BusinessException>(() => ImportLeavesAsync("leave.xlsx", LeaveOf(2, "L-u703-1", "u703", "员工七零三", JulyDay)));
        var schedule = await Should.ThrowAsync<BusinessException>(() => _pipeline.RunAsync(new ImportPayload(ImportKind.Schedule, "schedule.xlsx", false,
            new ScheduleParseResult(Array.Empty<ScheduleRow>(), Array.Empty<ImportRowError>()))));

        foreach (var ex in new[] { punch, leave, schedule })
        {
            ex.Code.ShouldBe(AttendanceErrorCodes.ImportHrRosterMissing);
        }
        (await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().GetCountAsync())).ShouldBe(0);
        (await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync())).ShouldBeEmpty();
        (await PendingRowsAsync("u703")).ShouldBeEmpty();

        // 导过任意一个月的花名册就放行，不要求覆盖打卡所在的月份
        await CreateGroupAsync("考勤组2");
        await _pipeline.RunAsync(new ImportPayload(ImportKind.HrRoster, "hr-roster.xlsx", false,
            HrRoster(HrRow("900001", "张一", "考勤组2")), new DateOnly(2025, 1, 1)));

        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, PunchFixture()));

        (await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().GetCountAsync())).ShouldBeGreaterThan(0);
    }

    private static LeaveRow LeaveRange(int rowNo, string externalId, string account, string name, DateOnly from, DateOnly to)
        => LeaveOf(rowNo, externalId, account, name, from) with { DateFrom = from, DateTo = to };

    private static MakeupRow MakeupOf(int rowNo, string externalId, string account, string name, DateOnly day)
        => new(new ApprovalHead(rowNo, externalId, account, name, WeComApprovalStatus.Approved, null, null, null, null),
            day, PunchType.CheckIn, "09:00-18:00", day.ToDateTime(new TimeOnly(9, 0)));

    private async Task ImportRosterMonthAsync(DateOnly month)
        => await _pipeline.RunAsync(new ImportPayload(ImportKind.HrRoster, "hr-roster.xlsx", false,
            HrRoster(HrRow("900001", "张一", "考勤组2")), month));

    [Fact]
    public async Task Approval_Rows_Entirely_Before_The_First_Roster_Month_Are_Skipped_Without_Staging_And_Picked_Up_After_An_Earlier_Roster()
    {
        TestHrRosterImportedGate.Enforce();
        await CreateGroupAsync("考勤组2");
        await ImportRosterMonthAsync(new DateOnly(2026, 6, 1));
        var bound = await SeedUnboundEmployeeAsync("员工C");
        var may = new DateOnly(2026, 5, 12);
        var rows = new[]
        {
            LeaveRange(2, "L-a", "ua", "员工A", may, may),
            LeaveRange(3, "L-b", "ub", "员工B", new DateOnly(2026, 5, 28), new DateOnly(2026, 6, 1)),
            LeaveRange(4, "L-c", "uc", "员工C", new DateOnly(2026, 6, 10), new DateOnly(2026, 6, 10))
        };
        ApprovalParseResult<MakeupRow> Makeups(params MakeupRow[] makeupRows) => new(makeupRows, Array.Empty<ImportRowError>());

        var batch = await ImportLeavesAsync("leave.xlsx", rows);
        var makeup = await _pipeline.RunAsync(new ImportPayload(ImportKind.Makeup, "makeup.xlsx", false,
            Makeups(MakeupOf(2, "M-a", "um", "员工M", new DateOnly(2026, 5, 20)), MakeupOf(3, "M-b", "un", "员工N", new DateOnly(2026, 6, 20)))));

        batch.Skips.Single(s => s.Reason == ImportSkipReason.BeforeRosterStart).Count.ShouldBe(1);
        batch.Skips.Single(s => s.Reason == ImportSkipReason.AccountNotBound).Count.ShouldBe(1);
        makeup.Skips.Single(s => s.Reason == ImportSkipReason.BeforeRosterStart).Count.ShouldBe(1);
        (await PendingRowsAsync("ua")).ShouldBeEmpty();
        (await PendingRowsAsync("um")).ShouldBeEmpty();
        (await PendingRowsAsync("ub")).ShouldHaveSingleItem();
        (await PendingRowsAsync("un")).ShouldHaveSingleItem();
        (await WithUnitOfWorkAsync(() => GetRequiredService<IUnboundAccountRepository>().GetListAsync())).Select(a => a.Account).ShouldNotContain("ua");
        (await WithUnitOfWorkAsync(async () => (await GetRequiredService<ILeaveRequestRepository>().GetListAsync()).Where(l => l.EmployeeId == bound.Id).ToList())).ShouldHaveSingleItem();

        await ImportRosterMonthAsync(new DateOnly(2026, 5, 1));
        var again = await ImportLeavesAsync("leave.xlsx", rows);
        var makeupAgain = await _pipeline.RunAsync(new ImportPayload(ImportKind.Makeup, "makeup.xlsx", false,
            Makeups(MakeupOf(2, "M-a", "um", "员工M", new DateOnly(2026, 5, 20)))));

        again.Skips.ShouldNotContain(s => s.Reason == ImportSkipReason.BeforeRosterStart);
        makeupAgain.Skips.ShouldNotContain(s => s.Reason == ImportSkipReason.BeforeRosterStart);
        (await PendingRowsAsync("ua")).ShouldHaveSingleItem();
        (await PendingRowsAsync("um")).ShouldHaveSingleItem();
        (await WithUnitOfWorkAsync(async () => (await GetRequiredService<ILeaveRequestRepository>().GetListAsync()).Count(l => l.EmployeeId == bound.Id))).ShouldBe(1);
    }
}
