using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Shouldly;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Import;

public class RosterImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly RosterImporter _importer;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly ImportBatchManager _batches;

    public RosterImporter_Tests()
    {
        _importer = GetRequiredService<RosterImporter>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _departments = GetRequiredService<IDepartmentRepository>();
        _batches = GetRequiredService<ImportBatchManager>();
    }

    private async Task<DateOnly> TodayAsync()
        => LocalTime.ToLocalDate(GetRequiredService<IClock>().Now, await GetRequiredService<ITenantTimeZoneProvider>().GetAsync());

    private Task<Employee?> FindAsync(string account)
        => WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, account));

    private static RosterParseResult Fixture()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("roster.xlsx"));
        return new WeComRosterFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    private Task<RosterImportPlan> RunAsync(bool dryRun = false) => WithUnitOfWorkAsync(() => _importer.RunAsync(Fixture(), dryRun));

    private async Task<Employee> SeedAsync(string account, string name, DateOnly? hire = null, DateOnly? leave = null)
    {
        var e = new Employee(Guid.NewGuid(), null, name);
        e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        e.CorrectHireDate(hire);
        if (leave is { } leaveDate) e.Terminate(leaveDate);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        return e;
    }

    [Fact]
    public async Task Swapping_The_Order_Of_A_Multi_Department_Path_Is_An_Update()
    {
        await RunAsync();
        var before = await FindAsync("u002");

        var swapped = new RosterParseResult(
            new[] { new RosterRow(1, "u002", "李二", "测试公司/中心E;测试公司/中心A/部门D", "专员", new DateOnly(2025, 3, 1)) },
            Array.Empty<ImportRowError>());
        var plan = await WithUnitOfWorkAsync(() => _importer.RunAsync(swapped, dryRun: false));

        var outcome = plan.Outcomes.Single(o => o.EmployeeExternalId == "u002");
        outcome.Action.ShouldBe(ImportAction.Updated);
        outcome.Message.ShouldNotBeNull();
        outcome.Message!.ShouldContain("部门 中心A/部门D；中心E → 中心E；中心A/部门D");
        plan.ReconcileEmployeeIds.ShouldContain(before!.Id);

        var after = await FindAsync("u002");
        var departments = (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).ToDictionary(d => d.Id);
        DepartmentPathText.Join(after!, departments).ShouldBe("中心E；中心A/部门D");
    }

    [Fact]
    public async Task Duplicate_Paths_Resolving_To_The_Same_Department_Are_Stored_And_Shown_Once()
    {
        var duplicate = new RosterParseResult(
            new[] { new RosterRow(1, "u010", "田七", "测试公司/中心A/部门D;测试公司/中心A/部门D", "专员", new DateOnly(2025, 3, 1)) },
            Array.Empty<ImportRowError>());

        var plan = await WithUnitOfWorkAsync(() => _importer.RunAsync(duplicate, dryRun: false));

        var outcome = plan.Outcomes.Single(o => o.EmployeeExternalId == "u010");
        outcome.Action.ShouldBe(ImportAction.Created);
        outcome.Message.ShouldNotBeNull();
        outcome.Message!.ShouldContain("新建：部门 中心A/部门D；职务");
        outcome.Message.ShouldNotContain("中心A/部门D；中心A/部门D");

        var created = await FindAsync("u010");
        created!.Departments.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Should_Create_Employees_With_Department_Paths_Title_And_Hire_Date_And_List_Them()
    {
        var plan = await RunAsync();

        plan.Outcomes.Count(o => o.Action == ImportAction.Created).ShouldBe(4);
        plan.Outcomes.Count(o => o.Action == ImportAction.Failed).ShouldBe(2);
        plan.ReconcileEmployeeIds.Count.ShouldBe(4);

        var u001 = await FindAsync("u001");
        u001!.Title.ShouldBe("测试工程师");
        u001.HireDate.ShouldBe(new DateOnly(2025, 3, 1));
        var departments = (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).ToDictionary(d => d.Id);
        departments[u001.DepartmentIdsInOrder()[0]].Name.ShouldBe("组C");
        DepartmentPathText.Join((await FindAsync("u002"))!, departments).ShouldBe("中心A/部门D；中心E");

        var batch = _batches.Create(ImportKind.Roster, "roster.xlsx", dryRun: false);
        _batches.Record(batch, plan.Outcomes, null, null);
        batch.Rows.Count(r => r.Outcome == ImportRowOutcome.Warning && r.Message.StartsWith("新建：")).ShouldBe(4);
    }

    [Fact]
    public async Task Should_Overwrite_Roster_Fields_Clear_A_Rehired_Leave_Date_And_Mark_Everyone_Seen()
    {
        var rehired = await SeedAsync("u002", "旧名", hire: new DateOnly(2024, 1, 1), leave: new DateOnly(2024, 5, 10));

        var plan = await RunAsync();

        var updated = plan.Outcomes.Single(o => o.EmployeeExternalId == "u002");
        updated.Action.ShouldBe(ImportAction.Updated);
        updated.ForceReport.ShouldBeTrue();
        updated.Message.ShouldNotBeNull();
        updated.Message!.ShouldContain("姓名 旧名 → 李二");
        updated.Message.ShouldContain("离职日期 2024-05-10 → 空");
        plan.Changed.ShouldContain(c => c.EmployeeId == rehired.Id && c.After.Last().LeaveDate == null);

        var stored = await WithUnitOfWorkAsync(() => _employees.GetAsync(rehired.Id));
        stored.Status.ShouldBe(EmployeeStatus.Active);
        stored.LeaveDate.ShouldBeNull();
        var today = await TodayAsync();
        stored.RosterSeenOn.ShouldBe(today);
        (await FindAsync("u001"))!.RosterSeenOn.ShouldBe(today);
    }

    [Fact]
    public async Task A_Leaver_Whose_Roster_Hire_Date_Is_Not_After_The_Leave_Date_Stays_Left()
    {
        // HR 在系统里登记了 9/10 离职，花名册是离职前导出的，入职日期仍是最初的 2025-03-01
        var left = await SeedAsync("u001", "旧名", hire: new DateOnly(2025, 3, 1), leave: new DateOnly(2025, 9, 10));
        // 花名册里没有入职日期的人同样判断不出返聘
        var noHire = await SeedAsync("u003", "王三", hire: null, leave: new DateOnly(2025, 9, 10));

        var plan = await RunAsync();

        var row = plan.Outcomes.Single(o => o.EmployeeExternalId == "u001");
        row.ForceReport.ShouldBeTrue();
        row.Message.ShouldNotBeNull();
        row.Message!.ShouldContain("未改回在职");
        row.Message.ShouldContain("姓名 旧名 → 张一");
        row.Message.ShouldNotContain("状态 离职 → 在职");
        plan.Changed.ShouldNotContain(c => c.EmployeeId == left.Id);
        var warning = plan.Outcomes.Single(o => o.Action == ImportAction.Warning && o.Message!.Contains("未改回在职"));
        warning.Message!.ShouldContain("u001");
        warning.Message!.ShouldContain("u003");

        var stored = await WithUnitOfWorkAsync(() => _employees.GetAsync(left.Id));
        stored.Status.ShouldBe(EmployeeStatus.Left);
        stored.LeaveDate.ShouldBe(new DateOnly(2025, 9, 10));
        stored.Name.ShouldBe("张一");
        stored.RosterSeenOn.ShouldBe(await TodayAsync());
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(noHire.Id))).Status.ShouldBe(EmployeeStatus.Left);
    }

    [Fact]
    public async Task A_Leaver_Back_On_The_Roster_With_The_Same_Hire_Date_Is_Rescheduled()
    {
        var legacy = await SeedAsync("u001", "张一", hire: new DateOnly(2025, 3, 1));
        await MarkLeftWithoutLeaveDateAsync(legacy.Id);

        var plan = await RunAsync();

        var rescheduled = plan.Outcomes.Single(o => o.EmployeeExternalId == "u001");
        rescheduled.Message.ShouldNotBeNull();
        rescheduled.Message!.ShouldContain("状态 离职 → 在职");
        plan.Changed.ShouldContain(c => c.EmployeeId == legacy.Id && c.Before.Count == 0 && c.After.Count == 1);
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(legacy.Id))).Status.ShouldBe(EmployeeStatus.Active);
    }

    [Fact]
    public async Task Dry_Run_Writes_Nothing()
    {
        var existing = await SeedAsync("u001", "旧名");
        var other = await SeedAsync("u002", "旧名");
        // 基准来自模块公共种子数据（张三/李四与研发中心/平台组），干跑前后应完全不变
        var employeesBefore = (await WithUnitOfWorkAsync(() => _employees.GetListAsync())).Count;
        var departmentsBefore = (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).Count;

        var plan = await RunAsync(dryRun: true);

        plan.Outcomes.Count(o => o.Action == ImportAction.Created).ShouldBe(2);
        plan.Outcomes.Single(o => o.EmployeeExternalId == "u001").Action.ShouldBe(ImportAction.Updated);
        (await WithUnitOfWorkAsync(() => _employees.GetListAsync())).Count.ShouldBe(employeesBefore);
        var stored = await WithUnitOfWorkAsync(() => _employees.GetAsync(existing.Id));
        stored.Name.ShouldBe("旧名");
        stored.RosterSeenOn.ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(other.Id))).Departments.ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).Count.ShouldBe(departmentsBefore);
    }

    [Fact]
    public async Task A_Second_Run_Changes_Nothing_But_Marks_Every_Roster_Employee_As_Seen_And_Warns_About_The_Missing()
    {
        await RunAsync();
        var created = await WithUnitOfWorkAsync(() => _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, ["u001", "u002", "u003", "u004"]));
        foreach (var e in created) e.MarkSeenInRoster(new DateOnly(2000, 1, 1));
        await WithUnitOfWorkAsync(() => _employees.UpdateManyAsync(created, autoSave: true));
        var absent = await SeedAsync("u900", "缺席者", hire: new DateOnly(2025, 1, 1));

        var plan = await RunAsync();

        var today = await TodayAsync();
        var noChange = plan.Outcomes.Where(o => o.SkipReason == ImportSkipReason.NoChange).Select(o => o.EmployeeExternalId!).ToList();
        noChange.Count.ShouldBe(4);
        plan.ReconcileEmployeeIds.ShouldBeEmpty();
        foreach (var account in noChange)
            (await FindAsync(account))!.RosterSeenOn.ShouldBe(today);
        // 不在花名册的在职员工只提醒，不判离职
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("u900"));
        var stillThere = await WithUnitOfWorkAsync(() => _employees.GetAsync(absent.Id));
        stillThere.Status.ShouldBe(EmployeeStatus.Active);
        stillThere.RosterSeenOn.ShouldBeNull();
    }

    private static RosterParseResult Roster(params (string Account, string Path)[] rows)
        => new(rows.Select((r, i) => new RosterRow(i + 1, r.Account, r.Account, r.Path, "专员", new DateOnly(2025, 3, 1))).ToArray(), Array.Empty<ImportRowError>());

    private Task<RosterImportPlan> RunAsync(RosterParseResult roster, bool dryRun = false) => WithUnitOfWorkAsync(() => _importer.RunAsync(roster, dryRun));

    private Task<Department> DepartmentAsync(string name)
        => WithUnitOfWorkAsync(async () => (await _departments.GetListAsync()).Single(d => d.Name == name));

    private Task SeedDepartmentRuleAsync(Guid departmentId, DateOnly? expiry)
        => WithUnitOfWorkAsync(() => GetRequiredService<IAssignmentRuleRepository>().InsertAsync(
            AssignmentRule.ForDepartment(Guid.NewGuid(), null, Guid.NewGuid(), departmentId, false, new DateOnly(2025, 1, 1), expiry, priority: 0), autoSave: true));

    private Task SeedTagDepartmentMemberAsync(Guid departmentId, bool tagActive)
        => WithUnitOfWorkAsync(async () =>
        {
            var tag = new EmployeeTag(Guid.NewGuid(), null, "标签" + Guid.NewGuid().ToString("N")[..6], TagSource.Manual).SetActive(tagActive);
            await GetRequiredService<IEmployeeTagRepository>().InsertAsync(tag, autoSave: true);
            await GetRequiredService<IEmployeeTagMemberRepository>().InsertAsync(EmployeeTagMember.ForDepartment(Guid.NewGuid(), null, tag.Id, departmentId, false), autoSave: true);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Stale_Department_Still_Referenced_Gets_Its_Own_Warning_With_Where_Its_People_Went(bool dryRun)
    {
        await RunAsync(Roster(("u101", "测试公司/中心A/旧组"), ("u102", "测试公司/中心A/旧组"), ("u103", "测试公司/中心A/旧组")));
        var old = await DepartmentAsync("旧组");
        await SeedDepartmentRuleAsync(old.Id, expiry: null);
        await SeedTagDepartmentMemberAsync(old.Id, tagActive: true);

        var plan = await RunAsync(Roster(("u101", "测试公司/中心A/新组"), ("u102", "测试公司/中心A/新组"), ("u103", "测试公司/中心B")), dryRun);

        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning
            && o.Message == "部门 中心A/旧组 不在本次花名册，原有的 3 人现在在 中心A/新组（2 人）、中心B（1 人）；中心A/旧组 上还有 1 条生效中的分配规则、1 条启用中标签的部门成员，请改到新部门");
        plan.Outcomes.ShouldNotContain(o => o.Message!.Contains("个部门不在本次花名册") && o.Message.Contains("旧组"));
    }

    [Fact]
    public async Task A_Stale_Department_With_Only_Expired_Rules_Or_Inactive_Tags_Stays_In_The_Summary()
    {
        await RunAsync(Roster(("u101", "测试公司/中心A/旧组")));
        var old = await DepartmentAsync("旧组");
        await SeedDepartmentRuleAsync(old.Id, expiry: (await TodayAsync()).AddDays(-1));
        await SeedTagDepartmentMemberAsync(old.Id, tagActive: false);

        var plan = await RunAsync(Roster(("u101", "测试公司/中心A/新组")));

        plan.Outcomes.ShouldNotContain(o => o.Message!.StartsWith("部门 中心A/旧组 不在本次花名册"));
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("个部门不在本次花名册（未删除）") && o.Message.Contains("旧组"));
    }

    [Fact]
    public async Task A_Renamed_Parent_Whose_Old_Sub_Departments_Are_All_Gone_Is_Stale_Too()
    {
        // 规则常设在上级、含子部门；旧上级下还挂着旧子部门，只看末级永远提醒不到它
        await RunAsync(Roster(("u101", "测试公司/中心A/组1"), ("u102", "测试公司/中心A/组1"), ("u103", "测试公司/中心A/组2")));
        await SeedDepartmentRuleAsync((await DepartmentAsync("中心A")).Id, expiry: null);

        var plan = await RunAsync(Roster(("u101", "测试公司/中心X/组1"), ("u102", "测试公司/中心X/组1"), ("u103", "测试公司/中心X/组2")));

        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning
            && o.Message == "部门 中心A 不在本次花名册，原属该部门及其下级部门的 3 人现在在 中心X/组1（2 人）、中心X/组2（1 人）；中心A 上还有 1 条生效中的分配规则，请改到新部门");
    }

    [Fact]
    public async Task A_Parent_With_A_Sub_Department_Still_In_The_Roster_Is_Not_Stale()
    {
        await RunAsync(Roster(("u101", "测试公司/中心A/旧组"), ("u102", "测试公司/中心A/留组")));
        await SeedDepartmentRuleAsync((await DepartmentAsync("中心A")).Id, expiry: null);

        var plan = await RunAsync(Roster(("u101", "测试公司/中心B"), ("u102", "测试公司/中心A/留组")));

        plan.Outcomes.ShouldNotContain(o => o.Message != null && o.Message.StartsWith("部门 中心A "));
        StaleSummaryItems(plan).ShouldNotContain("中心A");
        StaleSummaryItems(plan).ShouldContain("中心A/旧组");
    }

    private static string[] StaleSummaryItems(RosterImportPlan plan)
        => plan.Outcomes.Single(o => o.Message != null && o.Message.Contains("个部门不在本次花名册（未删除）："))
            .Message!.Split('：', 2)[1].Split('、');

    [Fact]
    public async Task Stale_Departments_Sharing_A_Name_Are_Listed_By_Path()
    {
        await RunAsync(Roster(("u101", "测试公司/中心A/小组"), ("u102", "测试公司/中心B/小组")));

        var plan = await RunAsync(Roster(("u101", "测试公司/中心A/新组"), ("u102", "测试公司/中心B/新组")));

        StaleSummaryItems(plan).ShouldContain("中心A/小组");
        StaleSummaryItems(plan).ShouldContain("中心B/小组");
    }

    private async Task<Employee> SeedRehiredAsync(string account, DateOnly rehiredOn)
    {
        var e = new Employee(Guid.NewGuid(), null, "旧名");
        e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        e.CorrectHireDate(new DateOnly(2024, 1, 1)).Terminate(new DateOnly(2024, 5, 10)).Rehire(rehiredOn);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        return e;
    }

    [Fact]
    public async Task A_Roster_Hire_Date_Before_The_Registered_Rehire_Keeps_The_Rehire_Date_Otherwise_It_Is_Taken()
    {
        var kept = await SeedRehiredAsync("u201", new DateOnly(2025, 6, 1));
        var later = await SeedRehiredAsync("u202", new DateOnly(2025, 6, 1));
        var neverRehired = await SeedAsync("u203", "旧名三", hire: new DateOnly(2025, 6, 1));

        var plan = await RunAsync(new RosterParseResult(new[]
        {
            new RosterRow(1, "u201", "新名", "测试公司/中心A", "专员", new DateOnly(2024, 1, 1)),
            new RosterRow(2, "u202", "旧名二", "测试公司/中心A", "专员", new DateOnly(2025, 7, 1)),
            new RosterRow(3, "u203", "旧名三", "测试公司/中心A", "专员", new DateOnly(2024, 1, 1))
        }, Array.Empty<ImportRowError>()));

        var row = plan.Outcomes.Single(o => o.EmployeeExternalId == "u201");
        row.Action.ShouldBe(ImportAction.Updated);
        row.Message!.ShouldContain("企微入职日期 2024-01-01 早于返聘日 2025-06-01，保留返聘日");
        row.Message.ShouldNotContain("入职日期 2025-06-01 →");
        plan.Changed.ShouldNotContain(c => c.EmployeeId == kept.Id);
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.StartsWith("1 名返聘员工的企微入职日期早于系统登记的返聘日") && o.Message.Contains("u201"));
        var stored = await WithUnitOfWorkAsync(() => _employees.GetAsync(kept.Id));
        stored.HireDate.ShouldBe(new DateOnly(2025, 6, 1));
        stored.Name.ShouldBe("新名");
        stored.Status.ShouldBe(EmployeeStatus.Active);

        plan.Outcomes.Single(o => o.EmployeeExternalId == "u202").Message!.ShouldContain("入职日期 2025-06-01 → 2025-07-01");
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(later.Id))).HireDate.ShouldBe(new DateOnly(2025, 7, 1));
        plan.Outcomes.Single(o => o.EmployeeExternalId == "u203").Message!.ShouldContain("入职日期 2025-06-01 → 2024-01-01");
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(neverRehired.Id))).HireDate.ShouldBe(new DateOnly(2024, 1, 1));
    }

    [Fact]
    public async Task Names_Taken_By_Another_Employee_Are_Refused_For_New_And_Renamed_Accounts()
    {
        await SeedAsync("u701", "重名丁");
        await SeedAsync("u711", "重名己", new DateOnly(2025, 1, 1));
        await SeedAsync("u712", "重名庚", new DateOnly(2025, 1, 1));
        var rows = new RosterParseResult([
            new RosterRow(2, "u702", "重名丁", null, null, new DateOnly(2026, 1, 1)),
            new RosterRow(3, "u703", "重名戊", null, null, new DateOnly(2026, 1, 1)),
            new RosterRow(4, "u704", "重名戊", null, null, new DateOnly(2026, 1, 1)),
            new RosterRow(5, "u712", "重名己", null, null, new DateOnly(2025, 1, 1))], []);

        var plan = await WithUnitOfWorkAsync(() => _importer.RunAsync(rows, dryRun: false));

        plan.Outcomes.Single(o => o.EmployeeExternalId == "u702").Action.ShouldBe(ImportAction.Failed);
        plan.Outcomes.Single(o => o.EmployeeExternalId == "u703").Action.ShouldBe(ImportAction.Created);
        var second = plan.Outcomes.Single(o => o.EmployeeExternalId == "u704");
        second.Action.ShouldBe(ImportAction.Failed);
        second.Message.ShouldNotBeNull();
        second.Message!.ShouldContain("姓名与其他员工重复");
        (await FindAsync("u702")).ShouldBeNull();
        (await FindAsync("u704")).ShouldBeNull();
        plan.Outcomes.Single(o => o.EmployeeExternalId == "u712").Action.ShouldBe(ImportAction.Failed);
        (await FindAsync("u712"))!.Name.ShouldBe("重名庚");
    }
}
