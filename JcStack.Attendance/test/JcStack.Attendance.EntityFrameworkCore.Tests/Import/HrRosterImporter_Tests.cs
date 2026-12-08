using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Parsing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class HrRosterImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly August = new(2026, 8, 1);
    private static readonly DateOnly September = new(2026, 9, 1);
    private readonly HrRosterImporter _importer;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;

    public HrRosterImporter_Tests()
    {
        _importer = GetRequiredService<HrRosterImporter>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _departments = GetRequiredService<IDepartmentRepository>();
    }

    private static HrRosterRow Row(int no, string? archive, string name, string? group = "考勤组2", DateOnly? hire = null, DateOnly? leave = null,
        string[]? departments = null, string? title = "专员")
        => new(no, archive, name, "男", "工厂甲", departments ?? new[] { "中心A", "部门B" }, title, "职员", group, hire ?? new DateOnly(2025, 1, 1), leave);

    private Task<HrRosterImportPlan> RunAsync(DateOnly month, params HrRosterRow[] rows)
        => WithUnitOfWorkAsync(() => _importer.RunAsync(new HrRosterParseResult(rows, Array.Empty<ImportRowError>()), month, dryRun: false));

    private Task<HrRosterImportPlan> DryRunAsync(DateOnly month, params HrRosterRow[] rows)
        => WithUnitOfWorkAsync(() => _importer.RunAsync(new HrRosterParseResult(rows, Array.Empty<ImportRowError>()), month, dryRun: true));

    private Task<List<Employee>> AllAsync() => WithUnitOfWorkAsync(() => _employees.GetListAsync(includeDetails: true));

    [Fact]
    public async Task Creates_Employees_With_Profile_Department_And_Leave_Date()
    {
        var plan = await RunAsync(August,
            Row(1, "900001", "张一"),
            Row(2, "900002", "李二", leave: new DateOnly(2026, 8, 20), departments: new[] { "中心A" }),
            Row(3, "900002", "王三"));

        var all = await AllAsync();
        var zhang = all.Single(e => e.Name == "张一");
        zhang.ArchiveNo.ShouldBe("900001");
        zhang.Gender.ShouldBe("男");
        zhang.Grade.ShouldBe("职员");
        zhang.Factory.ShouldBe("工厂甲");
        zhang.RosterGroupName.ShouldBe("考勤组2");
        zhang.Status.ShouldBe(EmployeeStatus.Active);
        var departments = (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).ToDictionary(d => d.Id);
        DepartmentPathText.Join(zhang, departments).ShouldBe("中心A/部门B");

        var li = all.Single(e => e.Name == "李二");
        li.Status.ShouldBe(EmployeeStatus.Left);
        li.LeaveDate.ShouldBe(new DateOnly(2026, 8, 20));
        // 档案编号只做记录：同号不同名是两个人
        all.Count(e => e.ArchiveNo == "900002").ShouldBe(2);

        plan.Members.Count.ShouldBe(3);
        plan.ReconcileEmployeeIds.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Leaver_With_The_Same_Hire_Date_And_No_Leave_Date_Is_Reopened()   // 情况 5
    {
        await RunAsync(new DateOnly(2026, 7, 1), Row(1, "900001", "张一", hire: new DateOnly(2024, 1, 1), leave: new DateOnly(2026, 7, 20)));

        var plan = await RunAsync(September, Row(1, "900001", "张一", hire: new DateOnly(2024, 1, 1)));

        var e = (await AllAsync()).Single(x => x.Name == "张一");
        e.Status.ShouldBe(EmployeeStatus.Active);
        e.LeaveDate.ShouldBeNull();
        e.Employments.ShouldHaveSingleItem();
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("离职已撤销"));
    }

    [Fact]
    public async Task Roster_Hire_Date_Inside_The_Previous_Span_Keeps_The_Rehire_Date()
    {
        var e0 = await SeedLeaverAsync("周七", hire: new DateOnly(2024, 1, 1), leave: new DateOnly(2026, 3, 31));
        await WithUnitOfWorkAsync(async () => { var x = await _employees.GetAsync(e0.Id); x.Rehire(new DateOnly(2026, 8, 1)); await _employees.UpdateAsync(x, autoSave: true); });

        var plan = await RunAsync(September, Row(1, "900020", "周七", hire: new DateOnly(2024, 1, 1)));

        var e = (await AllAsync()).Single(x => x.Id == e0.Id);
        e.HireDate.ShouldBe(new DateOnly(2026, 8, 1));
        e.Employments.Count.ShouldBe(2);
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("已保留返聘日期"));
    }

    [Fact]
    public async Task Reimporting_The_Same_Latest_Roster_Changes_Nothing()   // Review Focus 2
    {
        var rows = new[]
        {
            Row(1, "900001", "张一", hire: new DateOnly(2024, 1, 1), leave: new DateOnly(2026, 9, 5)),
            Row(2, "900001", "张一", hire: new DateOnly(2026, 9, 15)),
            Row(3, "900002", "李二"),
            Row(4, "900003", "王四", hire: new DateOnly(2026, 1, 1), leave: new DateOnly(2026, 8, 20))
        };
        await RunAsync(September, rows);
        var before = (await AllAsync()).ToDictionary(e => e.Id, e => (e.Status, Spans: e.Employments.ToList()));

        var plan = await RunAsync(September, rows);

        plan.Changed.ShouldBeEmpty();
        var all = await AllAsync();
        all.Count.ShouldBe(before.Count);
        foreach (var e in all)
        {
            e.Status.ShouldBe(before[e.Id].Status);
            e.Employments.ShouldBe(before[e.Id].Spans);
        }
    }

    [Fact]
    public async Task Dry_Run_Writes_Nothing()   // Review Focus 3
    {
        await RunAsync(August, Row(1, "900001", "张一", leave: new DateOnly(2026, 8, 10)), Row(2, "900002", "李二"));
        var before = (await AllAsync()).ToDictionary(e => e.Id, e => (e.Status, e.ArchiveNo, Spans: e.Employments.ToList()));
        var departmentCountBefore = (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).Count;

        var plan = await DryRunAsync(September,
            Row(1, "900009", "张一", hire: new DateOnly(2026, 9, 15), departments: new[] { "中心N" }),
            Row(2, "900010", "新人"));

        plan.Outcomes.ShouldContain(o => o.Message!.Contains("返聘"));
        plan.Outcomes.ShouldContain(o => o.Message!.Contains("已按离职处理"));
        var all = await AllAsync();
        all.Count.ShouldBe(before.Count);
        foreach (var e in all)
        {
            e.Status.ShouldBe(before[e.Id].Status);
            e.ArchiveNo.ShouldBe(before[e.Id].ArchiveNo);
            e.Employments.ShouldBe(before[e.Id].Spans);
        }
        (await WithUnitOfWorkAsync(() => _departments.GetListAsync())).Count.ShouldBe(departmentCountBefore);
    }

    [Fact]
    public async Task Older_Month_Adds_An_Earlier_Span_For_A_Rehired_Employee()
    {
        await MarkMonthImportedAsync(September);
        await RunAsync(September, Row(1, "900001", "张一", hire: new DateOnly(2026, 8, 1)));

        await RunAsync(new DateOnly(2026, 6, 1), Row(1, "900001", "张一", hire: new DateOnly(2025, 1, 1), leave: new DateOnly(2026, 6, 20)));

        var e = (await AllAsync()).Single(x => x.Name == "张一");
        e.Employments.Select(s => (s.HireDate, s.LeaveDate)).ShouldBe(new (DateOnly?, DateOnly?)[]
            { (new DateOnly(2025, 1, 1), new DateOnly(2026, 6, 20)), (new DateOnly(2026, 8, 1), null) });
        e.Status.ShouldBe(EmployeeStatus.Active);
    }

    [Fact]
    public async Task Same_Span_Takes_The_Corrected_Hire_Date_From_The_Roster()   // 情况 2
    {
        await RunAsync(August, Row(1, "900001", "张一", hire: new DateOnly(2025, 1, 1)));

        var plan = await RunAsync(September, Row(1, "900001", "张一", hire: new DateOnly(2025, 3, 1)));

        var e = (await AllAsync()).Single(x => x.Name == "张一");
        e.Status.ShouldBe(EmployeeStatus.Active);
        e.Employments.Select(s => (s.HireDate, s.LeaveDate)).ShouldBe(new (DateOnly?, DateOnly?)[] { (new DateOnly(2025, 3, 1), null) });
        plan.Changed.ShouldContain(c => c.EmployeeId == e.Id);
        plan.Outcomes.ShouldNotContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("返聘"));
    }

    private async Task<Employee> SeedLeaverAsync(string name, DateOnly? hire, DateOnly leave)
    {
        var e = new Employee(Guid.NewGuid(), null, name);
        if (hire != null) e.CorrectHireDate(hire);
        e.Terminate(leave);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        return e;
    }

    private async Task MarkMonthImportedAsync(DateOnly month)
    {
        var manager = GetRequiredService<ImportBatchManager>();
        var batches = GetRequiredService<IImportBatchRepository>();
        var batch = manager.Create(ImportKind.HrRoster, "hr-roster.xlsx", dryRun: false);
        manager.Record(batch, Array.Empty<ImportOutcome>(), month, month.AddMonths(1).AddDays(-1));
        await WithUnitOfWorkAsync(() => batches.InsertAsync(batch, autoSave: true));
    }
}
