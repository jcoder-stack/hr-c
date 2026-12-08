using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Guids;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class WeComAccountAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly Day1 = new(2026, 8, 3);
    private static readonly DateOnly Day2 = new(2026, 8, 4);

    private readonly IWeComAccountAppService _service;
    private readonly AttendanceImportPipeline _pipeline;
    private readonly IUnboundAccountRepository _unboundAccounts;
    private readonly IPendingAccountRowRepository _pendingRows;
    private readonly IEmployeeRepository _employees;
    private readonly IPunchRecordRepository _punches;
    private readonly IGuidGenerator _guidGenerator;

    public WeComAccountAppService_Tests()
    {
        _service = GetRequiredService<IWeComAccountAppService>();
        _pipeline = GetRequiredService<AttendanceImportPipeline>();
        _unboundAccounts = GetRequiredService<IUnboundAccountRepository>();
        _pendingRows = GetRequiredService<IPendingAccountRowRepository>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _punches = GetRequiredService<IPunchRecordRepository>();
        _guidGenerator = GetRequiredService<IGuidGenerator>();
    }

    private static PunchParseResult Punches(string account, string name)
        => new(
            new[]
            {
                new PunchRow(1, account, name, "公司/组A", "考勤组1", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常"),
                new PunchRow(2, account, name, "公司/组A", "考勤组1", "下班打卡", Day2, TimeSpan.FromHours(18), false, "正常")
            },
            Array.Empty<ImportRowError>(),
            Array.Empty<PunchSnapshotRow>(),
            DeclaredUtcOffsetHours: null);

    private Task<ImportBatch> ImportPunchesAsync(string account, string name, string fileName = "punch.xlsx")
        => _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, fileName, false, Punches(account, name)));

    /// <summary>给同一账号补一批请假审批，落到另一个批次、另一个导入种类——用于验证一个账号可能涉及多个批次。</summary>
    private Task<ImportBatch> ImportLeaveAsync(string account, string name, string fileName)
    {
        var head = new ApprovalHead(1, $"L-{account}-1", account, name, WeComApprovalStatus.Approved, null, null, null, null);
        var row = new LeaveRow(head, null, "事假", RequestGranularity.HalfDay, Day1, Day1, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);
        return _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, fileName, false,
            new ApprovalParseResult<LeaveRow>(new[] { row }, Array.Empty<ImportRowError>())));
    }

    private Task<Employee> SeedEmployeeAsync(string name, string? account = null)
        => WithUnitOfWorkAsync(async () =>
        {
            var employee = new Employee(_guidGenerator.Create(), null, name);
            if (account != null) employee.AddOrUpdateExternalId(_guidGenerator.Create(), ExternalIdProvider.WeCom, account, ExternalIdBindingSource.Manual);
            return await _employees.InsertAsync(employee, autoSave: true);
        });

    [Fact]
    public async Task List_Shows_Pending_Accounts_With_Row_Counts()
    {
        var punchBatch = await ImportPunchesAsync("u20", "员工二十", "punch.xlsx");
        var leaveBatch = await ImportLeaveAsync("u20", "员工二十", "leave.xlsx");

        var result = await _service.GetListAsync(new GetUnboundAccountListInput());

        var item = result.Items.Single(x => x.Account == "u20");
        item.SeenNames.ShouldContain("员工二十");
        item.Status.ShouldBe(UnboundAccountStatus.Pending);
        item.PendingRowCount.ShouldBe(3);
        item.BoundEmployeeId.ShouldBeNull();

        item.Batches.Count.ShouldBe(2);
        // 按批次新旧倒序：后导入的请假批次排在前面
        item.Batches[0].BatchId.ShouldBe(leaveBatch.Id);
        item.Batches[0].Kind.ShouldBe(ImportKind.Leave);
        item.Batches[0].FileName.ShouldBe("leave.xlsx");
        item.Batches[0].RowCount.ShouldBe(1);
        item.Batches[1].BatchId.ShouldBe(punchBatch.Id);
        item.Batches[1].Kind.ShouldBe(ImportKind.Punch);
        item.Batches[1].FileName.ShouldBe("punch.xlsx");
        item.Batches[1].RowCount.ShouldBe(2);
    }

    [Fact]
    public async Task Preview_Counts_Rows_Without_Writing_And_Leaves_Rule_Snapshots_Out_Of_The_Count()
    {
        var day0 = Day1.AddDays(-1);
        var parsed = Punches("u21", "员工二十一") with
        {
            Snapshots = new[] { new PunchSnapshotRow("u21", day0, "考勤组1", "09:00-18:00"), new PunchSnapshotRow("u21", Day1, "考勤组1", "09:00-18:00") }
        };
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, parsed));
        var employee = await SeedEmployeeAsync("员工二十一");

        var preview = await _service.PreviewBindAsync("u21", employee.Id);

        preview.EmployeeName.ShouldBe("员工二十一");
        preview.EmployeeCurrentAccount.ShouldBeNull();
        preview.RowsByKind[ImportKind.Punch].ShouldBe(2);
        preview.DataFrom.ShouldBe(day0);
        preview.DataTo.ShouldBe(Day2);
        preview.ClosedRows.ShouldBe(0);

        (await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u21")))!.Status.ShouldBe(UnboundAccountStatus.Pending);
        (await WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync("u21"))).Count.ShouldBe(4);
    }

    [Fact]
    public async Task Bind_Refuses_An_Employee_With_Another_Account_Otherwise_Replays_And_Marks_Bound()
    {
        await ImportPunchesAsync("u23-new", "员工二十三");
        var taken = await SeedEmployeeAsync("员工二十三", account: "u23-old");
        var ex = await Should.ThrowAsync<BusinessException>(
            () => _service.BindAsync("u23-new", new BindAccountInput { EmployeeId = taken.Id }));
        ex.Code.ShouldBe(AttendanceErrorCodes.EmployeeAlreadyBound);
        (await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u23-new")))!.Status.ShouldBe(UnboundAccountStatus.Pending);

        var batch = await ImportPunchesAsync("u22", "员工二十二");
        var employee = await SeedEmployeeAsync("员工二十二");

        var result = await _service.BindAsync("u22", new BindAccountInput { EmployeeId = employee.Id });

        result.Created.ShouldBe(2);
        result.BatchIds.ShouldBe(new[] { batch.Id });
        (await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u22")))!.Status.ShouldBe(UnboundAccountStatus.Bound);
        (await WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync("u22"))).ShouldBeEmpty();
        var punches = await WithUnitOfWorkAsync(async () => (await _punches.GetListAsync()).Where(p => p.EmployeeId == employee.Id).ToList());
        punches.Count.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(employee.Id, includeDetails: true)))
            .FindExternalId(ExternalIdProvider.WeCom).ShouldBe("u22");
    }

    [Fact]
    public async Task Ignore_Drops_Staged_Rows()
    {
        await ImportPunchesAsync("u24", "员工二十四");

        await _service.IgnoreAsync("u24");

        (await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u24")))!.Status.ShouldBe(UnboundAccountStatus.Ignored);
        (await WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync("u24"))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Unbind_Reopens_The_Account_And_Lists_Batches_Of_Every_Kind_In_Import_Order()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u25");
        var employeeId = (await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u25")))!.Id;
        var punchBatch = await ImportPunchesAsync("u25", "u25", "punch-u25.xlsx");
        var leaveBatch = await ImportLeaveAsync("u25", "u25", "leave-u25.xlsx");

        var result = await _service.UnbindAsync(employeeId);

        result.Account.ShouldBe("u25");
        result.AffectedBatchIds.ShouldBe(new[] { punchBatch.Id, leaveBatch.Id });
        result.AffectedBatches.Select(b => (b.BatchId, b.FileName, b.Kind)).ShouldBe(new[]
        {
            (punchBatch.Id, "punch-u25.xlsx", ImportKind.Punch),
            (leaveBatch.Id, "leave-u25.xlsx", ImportKind.Leave)
        });
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(employeeId, includeDetails: true)))
            .FindExternalId(ExternalIdProvider.WeCom).ShouldBeNull();
        var reopened = await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u25"));
        reopened.ShouldNotBeNull();
        reopened!.Status.ShouldBe(UnboundAccountStatus.Pending);
        reopened.Reason.ShouldBe(UnboundAccountReason.UnboundByHr);
    }

    [Fact]
    public async Task Unbinding_A_Manually_Bound_Account_Replaces_Its_Old_Reason()
    {
        await ImportPunchesAsync("u28", "员工二十八");
        (await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u28")))!.Reason.ShouldBe(UnboundAccountReason.NotInRoster);
        var employee = await SeedEmployeeAsync("另一个名字");
        await _service.BindAsync("u28", new BindAccountInput { EmployeeId = employee.Id });

        await _service.UnbindAsync(employee.Id);

        var account = await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u28"));
        account!.Status.ShouldBe(UnboundAccountStatus.Pending);
        account.Reason.ShouldBe(UnboundAccountReason.UnboundByHr);
    }

    [Fact]
    public async Task Unbinding_An_Auto_Bound_Account_Keeps_It_From_Being_Auto_Bound_Again()
    {
        var employee = await SeedEmployeeAsync("员工二十六");
        await ImportPunchesAsync("u26", "员工二十六");
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(employee.Id, includeDetails: true))).FindExternalId(ExternalIdProvider.WeCom).ShouldBe("u26");

        await _service.UnbindAsync(employee.Id);
        await ImportPunchesAsync("u26", "员工二十六", "punch-again.xlsx");

        (await WithUnitOfWorkAsync(() => _employees.GetAsync(employee.Id, includeDetails: true))).FindExternalId(ExternalIdProvider.WeCom).ShouldBeNull();
        var account = await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u26"));
        account!.Status.ShouldBe(UnboundAccountStatus.Pending);
        account.AutoBindBlocked.ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync("u26"))).Count.ShouldBe(2);

        await _service.BindAsync("u26", new BindAccountInput { EmployeeId = employee.Id });

        (await WithUnitOfWorkAsync(() => _unboundAccounts.FindByAccountAsync("u26")))!.AutoBindBlocked.ShouldBeFalse();
    }

    [Fact]
    public async Task Bind_Skips_And_Clears_Staged_Approval_Rows_Before_The_First_Roster_Month()
    {
        // 规则上线前已暂存的 5 月审批：先在没有花名册时暂存，再只导入 6 月花名册
        var mayDay = new DateOnly(2026, 5, 12);
        var head = new ApprovalHead(1, "L-u90-1", "u90", "员工九十", WeComApprovalStatus.Approved, null, null, null, null);
        var row = new LeaveRow(head, null, "事假", RequestGranularity.HalfDay, mayDay, mayDay, DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1m, DurationUnit.Days);
        await _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, "leave.xlsx", false, new ApprovalParseResult<LeaveRow>(new[] { row }, Array.Empty<ImportRowError>())));
        await _pipeline.RunAsync(new ImportPayload(ImportKind.HrRoster, "hr-roster.xlsx", false,
            new HrRosterParseResult(new[] { new HrRosterRow(1, "900001", "张一", "男", null, new[] { "中心A" }, null, null, "考勤组2", new DateOnly(2025, 1, 1), null) }, Array.Empty<ImportRowError>()),
            new DateOnly(2026, 6, 1)));
        var employee = await SeedEmployeeAsync("员工九十");
        (await WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync("u90"))).Count.ShouldBe(1);

        var preview = await _service.PreviewBindAsync("u90", employee.Id);
        var result = await _service.BindAsync("u90", new BindAccountInput { EmployeeId = employee.Id });

        preview.RowsByKind.ShouldNotContainKey(ImportKind.Leave);
        result.Created.ShouldBe(0);
        result.SkippedOther.ShouldBe(1);
        (await WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync("u90"))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().GetListAsync())).ShouldBeEmpty();
    }
}
