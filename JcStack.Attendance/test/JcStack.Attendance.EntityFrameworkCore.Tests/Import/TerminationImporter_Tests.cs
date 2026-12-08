using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class TerminationImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly TerminationImporter _importer;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;

    public TerminationImporter_Tests()
    {
        _importer = GetRequiredService<TerminationImporter>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _departments = GetRequiredService<IDepartmentRepository>();
    }

    private async Task<Guid> SeedDepartmentAsync(string name)
    {
        var d = new Department(Guid.NewGuid(), name);
        await WithUnitOfWorkAsync(() => _departments.InsertAsync(d, autoSave: true));
        return d.Id;
    }

    private Task<Employee?> FindByAccountAsync(string account)
        => WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, account, includeDetails: true));

    private async Task<Guid> SeedAsync(string account, DateOnly hire)
    {
        var e = new Employee(Guid.NewGuid(), null, account);
        e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        e.CorrectHireDate(hire);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        return e.Id;
    }

    private async Task<Guid> SeedSeenInRosterAsync(string account, DateOnly hire, DateOnly seen)
    {
        var e = new Employee(Guid.NewGuid(), null, account);
        e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        e.CorrectHireDate(hire);
        e.MarkSeenInRoster(seen);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        return e.Id;
    }

    private Task<TerminationImportPlan> RunRowAsync(string account, DateOnly leaveDate, string? department = null, bool dryRun = false)
        => WithUnitOfWorkAsync(() => _importer.RunAsync(new TerminationParseResult([new TerminationRow(2, account, leaveDate, account, department, null)], []), dryRun));

    // 存量「离职无日期」的人原本不算在职，补上离职日期后反而在离职日前在职
    private static void AssertTerminated(Schedule.EmploymentChange change, Guid employeeId, bool wasEmployed = true)
    {
        change.EmployeeId.ShouldBe(employeeId);
        change.Before.ShouldBe(wasEmployed ? new[] { new EmploymentSpan(new DateOnly(2025, 3, 1), null) } : Array.Empty<EmploymentSpan>());
        change.After.ShouldBe(new[] { new EmploymentSpan(new DateOnly(2025, 3, 1), new DateOnly(2026, 8, 27)) });
    }

    private Task<TerminationImportPlan> RunAsync(bool dryRun = false)
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("termination.xlsx"));
        var parsed = new WeComTerminationFormat().Parse(new MiniExcelWeComFileReader(), stream);
        return WithUnitOfWorkAsync(() => _importer.RunAsync(parsed, dryRun));
    }

    [Fact]
    public async Task Should_Apply_The_Latest_Record_Skip_Rehires_And_Unknown_Accounts()
    {
        var leaver = await SeedAsync("u002", new DateOnly(2025, 3, 1));
        var rehired = await SeedAsync("u001", new DateOnly(2025, 3, 1));

        var dry = await RunAsync(dryRun: true);
        dry.Outcomes.Single(o => o.Action == ImportAction.Updated).EmployeeExternalId.ShouldBe("u002");
        dry.Changed.ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(leaver))).Status.ShouldBe(EmployeeStatus.Active);

        var plan = await RunAsync();

        plan.Outcomes.Single(o => o.Action == ImportAction.Updated).EmployeeExternalId.ShouldBe("u002");
        AssertTerminated(plan.Changed.ShouldHaveSingleItem(), leaver);
        var rehiredOutcome = plan.Outcomes.Single(o => o.EmployeeExternalId == "u001");
        rehiredOutcome.Message.ShouldNotBeNull();
        rehiredOutcome.Message!.ShouldContain("已返聘");
        plan.Outcomes.Single(o => o.EmployeeExternalId == "u404").SkipReason.ShouldBe(ImportSkipReason.AccountNotInRoster);
        plan.Outcomes.Count(o => o.Action == ImportAction.Failed).ShouldBe(1);
        var stored = await WithUnitOfWorkAsync(() => _employees.GetAsync(leaver));
        stored.LeaveDate.ShouldBe(new DateOnly(2026, 8, 27));
        stored.Status.ShouldBe(EmployeeStatus.Left);
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(rehired))).Status.ShouldBe(EmployeeStatus.Active);

        var second = await RunAsync();
        second.Outcomes.ShouldNotContain(o => o.Action == ImportAction.Updated);
        second.Changed.ShouldBeEmpty();
    }

    [Fact]
    public async Task Backfills_The_Leave_Date_Of_A_Legacy_Leaver_Who_Has_None()
    {
        var legacy = await SeedAsync("u002", new DateOnly(2025, 3, 1));
        await MarkLeftWithoutLeaveDateAsync(legacy);

        var plan = await RunAsync();

        var outcome = plan.Outcomes.Single(o => o.EmployeeExternalId == "u002" && o.Action == ImportAction.Updated);
        outcome.Message.ShouldNotBeNull();
        outcome.Message!.ShouldContain("离职日期 空 → 2026-08-27");
        outcome.Message.ShouldNotContain("状态");
        AssertTerminated(plan.Changed.ShouldHaveSingleItem(), legacy, wasEmployed: false);
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(legacy))).LeaveDate.ShouldBe(new DateOnly(2026, 8, 27));
    }

    [Fact]
    public async Task A_Leave_Record_Older_Than_The_Latest_Roster_Belongs_To_A_Previous_Employment_A_Later_One_Terminates()
    {
        // 企微返聘后花名册保留最初的入职日期，只能靠「在最近一次花名册里」判断离职记录已过时
        var id = await SeedSeenInRosterAsync("u300", new DateOnly(2020, 8, 26), new DateOnly(2026, 9, 23));

        var plan = await RunRowAsync("u300", new DateOnly(2024, 10, 21));

        var outcome = plan.Outcomes.ShouldHaveSingleItem();
        outcome.Action.ShouldBe(ImportAction.Skipped);
        outcome.ForceReport.ShouldBeTrue();
        outcome.SkipReason.ShouldBe(ImportSkipReason.NoChange);
        outcome.Message.ShouldBe("仍在最近一次在职花名册中（2026-09-23），离职记录属于上一段任职");
        plan.Changed.ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(id))).Status.ShouldBe(EmployeeStatus.Active);

        (await RunRowAsync("u300", new DateOnly(2026, 9, 24))).Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        var stored = await WithUnitOfWorkAsync(() => _employees.GetAsync(id));
        stored.Status.ShouldBe(EmployeeStatus.Left);
        stored.LeaveDate.ShouldBe(new DateOnly(2026, 9, 24));
    }

    [Fact]
    public async Task Someone_Missing_From_A_Later_Roster_Can_Be_Terminated_By_An_Older_Leave_Record()
    {
        var id = await SeedSeenInRosterAsync("u300", new DateOnly(2020, 8, 26), new DateOnly(2026, 9, 25));
        await SeedSeenInRosterAsync("u301", new DateOnly(2021, 1, 4), new DateOnly(2026, 10, 20));

        var plan = await RunRowAsync("u300", new DateOnly(2026, 9, 22));

        plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        var stored = await WithUnitOfWorkAsync(() => _employees.GetAsync(id));
        stored.Status.ShouldBe(EmployeeStatus.Left);
        stored.LeaveDate.ShouldBe(new DateOnly(2026, 9, 22));
    }

    [Fact]
    public async Task Without_Any_Roster_Import_Leave_Records_Apply_But_Unknown_Accounts_Are_Skipped()
    {
        var id = await SeedAsync("u300", new DateOnly(2020, 8, 26));

        (await RunRowAsync("u300", new DateOnly(2024, 10, 21))).Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        (await WithUnitOfWorkAsync(() => _employees.GetAsync(id))).Status.ShouldBe(EmployeeStatus.Left);

        var outcome = (await RunRowAsync("u404", new DateOnly(2026, 8, 1))).Outcomes.ShouldHaveSingleItem();
        outcome.Action.ShouldBe(ImportAction.Skipped);
        outcome.SkipReason.ShouldBe(ImportSkipReason.AccountNotInRoster);
        outcome.Message.ShouldNotBeNull();
        outcome.Message!.ShouldContain("先导入花名册");
        (await FindByAccountAsync("u404")).ShouldBeNull();
    }

    [Fact]
    public async Task An_Unknown_Account_Becomes_A_Leaver_Once_A_Roster_Has_Been_Imported()
    {
        await SeedSeenInRosterAsync("u300", new DateOnly(2020, 8, 26), new DateOnly(2026, 9, 23));
        var dept = await SeedDepartmentAsync("部门D");

        var plan = await RunAsync();

        var created = plan.Outcomes.Single(o => o.EmployeeExternalId == "u404");
        created.Action.ShouldBe(ImportAction.Created);
        created.ForceReport.ShouldBeTrue();
        plan.Changed.ShouldBeEmpty();
        var warning = plan.Outcomes.Single(o => o.Action == ImportAction.Warning);
        warning.Message.ShouldNotBeNull();
        warning.Message!.ShouldContain("2026-09-23");
        warning.Message.ShouldContain("3 个账号");

        var stored = (await FindByAccountAsync("u404")).ShouldNotBeNull();
        stored.Name.ShouldBe("周七");
        stored.Status.ShouldBe(EmployeeStatus.Left);
        stored.LeaveDate.ShouldBe(new DateOnly(2026, 8, 1));
        stored.HireDate.ShouldBeNull();
        stored.RosterSeenOn.ShouldBeNull();
        stored.DepartmentIdsInOrder().ShouldBe([dept]);
        // 同一账号多条只取最新一条
        (await FindByAccountAsync("u002")).ShouldNotBeNull().LeaveDate.ShouldBe(new DateOnly(2026, 8, 27));
    }

    [Fact]
    public async Task New_Leavers_Get_No_Department_When_It_Is_Ambiguous_Or_Unknown_And_A_Taken_Name_Is_Refused()
    {
        await SeedSeenInRosterAsync("u300", new DateOnly(2020, 8, 26), new DateOnly(2026, 9, 23));
        await SeedDepartmentAsync("A拉");
        await SeedDepartmentAsync("A拉");

        var ambiguous = await RunRowAsync("u501", new DateOnly(2026, 7, 1), "A拉");
        var unknown = await RunRowAsync("u502", new DateOnly(2026, 7, 1), "已撤销组");
        var sameName = await WithUnitOfWorkAsync(() => _importer.RunAsync(new TerminationParseResult(new[]
        {
            new TerminationRow(2, "u601", new DateOnly(2026, 8, 1), "同名丙", null, null),
            new TerminationRow(3, "u602", new DateOnly(2026, 8, 2), "同名丙", null, null)
        }, []), dryRun: false));

        ambiguous.Outcomes.Single(o => o.EmployeeExternalId == "u501").Message!.ShouldContain("2 个同名");
        unknown.Outcomes.Single(o => o.EmployeeExternalId == "u502").Message!.ShouldContain("未找到");
        (await FindByAccountAsync("u501")).ShouldNotBeNull().DepartmentIdsInOrder().ShouldBeEmpty();
        (await FindByAccountAsync("u502")).ShouldNotBeNull().DepartmentIdsInOrder().ShouldBeEmpty();
        sameName.Outcomes.Single(o => o.EmployeeExternalId == "u601").Action.ShouldBe(ImportAction.Created);
        var failed = sameName.Outcomes.Single(o => o.EmployeeExternalId == "u602");
        failed.Action.ShouldBe(ImportAction.Failed);
        failed.Message.ShouldNotBeNull();
        failed.Message!.ShouldContain("姓名与其他员工重复");
        (await FindByAccountAsync("u601")).ShouldNotBeNull();
        (await FindByAccountAsync("u602")).ShouldBeNull();
    }

    [Fact]
    public async Task A_New_Leaver_Is_Only_Reported_On_A_Dry_Run_And_Created_Once()
    {
        await SeedSeenInRosterAsync("u300", new DateOnly(2020, 8, 26), new DateOnly(2026, 9, 23));

        var dry = await RunRowAsync("u404", new DateOnly(2026, 8, 1), dryRun: true);
        dry.Outcomes.ShouldContain(o => o.EmployeeExternalId == "u404" && o.Action == ImportAction.Created);
        (await FindByAccountAsync("u404")).ShouldBeNull();

        await RunRowAsync("u404", new DateOnly(2026, 8, 1));
        var plan = await RunRowAsync("u404", new DateOnly(2026, 8, 1));

        plan.Outcomes.ShouldHaveSingleItem().SkipReason.ShouldBe(ImportSkipReason.NoChange);
    }

    [Fact]
    public async Task A_Later_Roster_Brings_A_Wrongly_Created_Leaver_Back()
    {
        // 花名册陈旧时，导出后返聘的人会被误建为离职；下一次花名册按账号找到他并置回在职
        await SeedSeenInRosterAsync("u300", new DateOnly(2020, 8, 26), new DateOnly(2026, 9, 23));
        await RunRowAsync("u404", new DateOnly(2025, 3, 1));
        var leaver = (await FindByAccountAsync("u404")).ShouldNotBeNull();
        leaver.Status.ShouldBe(EmployeeStatus.Left);
        var roster = GetRequiredService<RosterImporter>();

        await WithUnitOfWorkAsync(() => roster.RunAsync(new RosterParseResult([new RosterRow(3, "u404", "周七", null, null, new DateOnly(2026, 9, 1))], []), dryRun: false));

        var stored = (await FindByAccountAsync("u404")).ShouldNotBeNull();
        stored.Id.ShouldBe(leaver.Id);
        stored.Status.ShouldBe(EmployeeStatus.Active);
        stored.LeaveDate.ShouldBeNull();
        stored.HireDate.ShouldBe(new DateOnly(2026, 9, 1));
    }
}
