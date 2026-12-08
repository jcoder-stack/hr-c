using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Import;

public class HrRosterImporter_Tests
{
    private static readonly DateOnly June = new(2026, 6, 1);
    private static readonly DateOnly July = new(2026, 7, 1);
    private static readonly DateOnly August = new(2026, 8, 1);
    private static readonly DateOnly September = new(2026, 9, 1);
    private static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    private static HrRosterRow Row(int no, string? archive, string name, string? group = "考勤组2", DateOnly? hire = null, DateOnly? leave = null,
        string[]? departments = null, string? title = "专员")
        => new(no, archive, name, "男", "工厂甲", departments ?? new[] { "中心A", "部门B" }, title, "职员", group, hire ?? new DateOnly(2025, 1, 1), leave);

    private static Employee Person(string name, DateOnly? hire = null, DateOnly? leave = null, DateOnly? lastRosterMonth = null, string? archiveNo = null)
    {
        var e = new Employee(Guid.NewGuid(), null, name);
        e.CorrectHireDate(hire);
        if (leave is { } l) e.Terminate(l);
        if (lastRosterMonth is { } m) e.MarkOnRosterMonth(m);
        if (archiveNo != null) e.SetRosterProfile(archiveNo, null, null, null, null);
        return e;
    }

    private static (DateOnly?, DateOnly?)[] Spans(Employee e) => e.Employments.Select(s => (s.HireDate, s.LeaveDate)).ToArray();

    [Fact]
    public async Task Empty_First_Level_Department_Attaches_Under_The_Existing_Roster_Root_With_A_Warning()
    {
        var h = new Harness { Root = " 测试公司 " };
        var company = h.AddDepartment("测试公司");

        var plan = await h.RunAsync(August,
            Row(1, "900201", "钱一", departments: new[] { "行政部" }) with { FirstLevelDepartmentEmpty = true },
            Row(2, "900202", "钱二", departments: Array.Empty<string>()) with { FirstLevelDepartmentEmpty = true },
            Row(3, "900203", "钱三"));

        var departments = h.DepartmentsById();
        var admin = departments[h.Named("钱一").DepartmentIdsInOrder().Single()];
        admin.Name.ShouldBe("行政部");
        admin.ParentId.ShouldBe(company.Id);
        h.Named("钱二").DepartmentIdsInOrder().ShouldBe(new[] { company.Id });
        h.Departments.Single(d => d.Name == "中心A").ParentId.ShouldBe(company.Id);
        var warning = plan.Outcomes.Single(o => o.Action == ImportAction.Warning && o.Message!.Contains("一级部门为空")).Message!;
        warning.ShouldContain("900201");
        warning.ShouldContain("900202");
        warning.ShouldNotContain("900203");
    }

    [Fact]
    public async Task Missing_Roster_Root_Is_Created_On_A_Real_Run_And_First_Levels_Go_Under_It()
    {
        var h = new Harness { Root = "新公司" };
        var rows = new[]
        {
            Row(1, "900301", "孙一"), Row(2, "900302", "孙二", departments: new[] { "中心A" }),
            Row(3, "900303", "孙三", departments: new[] { "行政部" }) with { FirstLevelDepartmentEmpty = true }
        };

        await h.DryRunAsync(August, rows);
        h.Departments.ShouldBeEmpty();

        await h.RunAsync(August, rows);

        h.Departments.Count(d => d.Name == "新公司").ShouldBe(1);
        h.Departments.Single(d => d.Name == "新公司").ParentId.ShouldBeNull();
        h.PathOf("孙一").ShouldBe("新公司/中心A/部门B");
        h.PathOf("孙二").ShouldBe("新公司/中心A");
        h.PathOf("孙三").ShouldBe("新公司/行政部");
    }

    [Fact]
    public async Task Setting_The_Root_After_A_First_Import_Reparents_First_Levels_And_Warns()
    {
        var h = new Harness();
        var rows = new[] { Row(1, "900301", "孙一"), Row(2, "900302", "孙二", departments: new[] { "中心B" }) };
        await h.RunAsync(August, rows);
        h.Root = "新公司";

        var plan = await h.RunAsync(August, rows);

        var warning = plan.Outcomes.Single(o => o.Action == ImportAction.Warning && o.Message!.Contains("原有一级部门已挂到花名册根部门「新公司」下"));
        warning.Message.ShouldContain("中心A");
        warning.Message.ShouldContain("中心B");
        h.Departments.Count(d => d.Name == "中心A").ShouldBe(1);
        var root = h.Departments.Single(d => d.Name == "新公司");
        h.Departments.Single(d => d.Name == "中心A").ParentId.ShouldBe(root.Id);
        h.Departments.Single(d => d.Name == "中心B").ParentId.ShouldBe(root.Id);
    }

    [Fact]
    public async Task Root_Name_Not_Existing_While_First_Levels_Hang_Under_Another_Top_Level_Warns_Without_Creating()
    {
        var h = new Harness { Root = "新公司" };
        var oldRoot = h.AddDepartment("旧公司");
        h.AddDepartment("中心A", oldRoot);

        var plan = await h.DryRunAsync(August, Row(1, "900301", "孙一"));

        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.StartsWith("花名册根部门「新公司」不存在，将新建；现有的一级部门挂在「旧公司」下"));
        h.Departments.ShouldNotContain(d => d.Name == "新公司");
        h.Departments.Count(d => d.Name == "中心A").ShouldBe(1);
    }

    [Fact]
    public async Task Empty_Department_Levels_Without_A_Roster_Root_Attach_What_Is_Left_And_Say_What_Happened()
    {
        var h = new Harness();

        var plan = await h.RunAsync(August,
            Row(1, "900201", "钱一", departments: new[] { "中心A", "组C" }) with { MiddleLevelDepartmentEmpty = true },
            Row(2, "900202", "钱二", departments: new[] { "中心A", "组C" }) with { MiddleLevelDepartmentEmpty = true },
            Row(3, "900203", "钱三", departments: new[] { "中心A", "部门B", "组D" }),
            Row(4, "900204", "钱四", departments: new[] { "行政部" }) with { FirstLevelDepartmentEmpty = true },
            Row(5, "900205", "钱五", departments: Array.Empty<string>()) with { FirstLevelDepartmentEmpty = true });

        h.PathOf("钱一").ShouldBe("中心A/组C");
        var admin = h.DepartmentsById()[h.Named("钱四").DepartmentIdsInOrder().Single()];
        admin.Name.ShouldBe("行政部");
        admin.ParentId.ShouldBeNull();
        h.Named("钱五").DepartmentIdsInOrder().ShouldBeEmpty();

        var warnings = plan.Outcomes.Where(o => o.Action == ImportAction.Warning).Select(o => o.Message).ToList();
        warnings.ShouldContain("2 行二级部门为空，三级部门已直接挂到一级下：900201、900202");
        warnings.ShouldContain("1 行一级部门为空，已按其余层级挂部门（未设置花名册根部门）：900204");
        warnings.ShouldContain("1 行部门全为空且未设置花名册根部门，未设置部门：900205");
        warnings.ShouldNotContain(m => m!.Contains("已挂到花名册根部门"));
    }

    [Fact]
    public async Task First_Import_Attaches_To_The_Existing_WeCom_Employee_By_Unique_Name()
    {
        var h = new Harness();
        var existing = h.Add(Person("张一", hire: D(1, 1, 2024)));
        existing.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "zhangyi");

        await h.RunAsync(August, Row(1, "900001", "张一"));

        h.Inserted.ShouldBeEmpty();
        existing.ArchiveNo.ShouldBe("900001");
        existing.FindExternalId(ExternalIdProvider.WeCom).ShouldBe("zhangyi");
    }

    [Fact]
    public async Task Swapped_And_Reused_Archive_Numbers_Follow_The_Name()
    {
        var h = new Harness();
        var zhang = h.Add(Person("张一", lastRosterMonth: August, archiveNo: "900001"));
        var li = h.Add(Person("李二", lastRosterMonth: August, archiveNo: "900002"));
        var zhou = h.Add(Person("周一", lastRosterMonth: August, archiveNo: "900620"));
        var wu = h.Add(Person("吴二", lastRosterMonth: August, archiveNo: "900621"));

        var plan = await h.RunAsync(September,
            Row(1, "900002", "张一"), Row(2, "900001", "李二"), Row(3, "900620", "吴二"), Row(4, "900621", "郑三"));

        plan.Outcomes.ShouldNotContain(o => o.Action == ImportAction.Failed);
        zhang.ArchiveNo.ShouldBe("900002");
        li.ArchiveNo.ShouldBe("900001");
        wu.ArchiveNo.ShouldBe("900620");
        h.Inserted.ShouldHaveSingleItem().ArchiveNo.ShouldBe("900621");
        h.Inserted[0].Name.ShouldBe("郑三");
        zhou.ArchiveNo.ShouldBe("900620");
        zhou.Status.ShouldBe(EmployeeStatus.Left);
        zhou.LeaveDate.ShouldBe(D(8, 31));
    }

    [Fact]
    public async Task Open_Rows_Sharing_A_Name_Reject_The_Whole_File_Whatever_Their_Archive_Numbers_Even_In_A_Dry_Run()
    {
        var h = new Harness();
        var zhang = h.Add(Person("张一", hire: D(1, 1, 2024)));
        var rows = new[]
        {
            Row(1, "900001", "钱七"), Row(2, "900001", "钱七"), Row(3, null, "钱七"), Row(4, "900002", "钱七"),
            Row(5, "900011", "张一"), Row(6, "900019", "张一")
        };

        var dryRun = await Should.ThrowAsync<BusinessException>(() => h.DryRunAsync(August, rows));
        var run = await Should.ThrowAsync<BusinessException>(() => h.RunAsync(August, rows));

        foreach (var ex in new[] { dryRun, run })
        {
            ex.Code.ShouldBe(AttendanceErrorCodes.HrRosterOpenRowsShareName);
            ex.Data["Names"]!.ToString()!.ShouldContain("钱七（第 1、2、3、4 行）");
            ex.Data["Names"]!.ToString()!.ShouldContain("张一（第 5、6 行）");
        }
        h.ShouldHaveWrittenNoEmployees();
        zhang.ArchiveNo.ShouldBeNull();
    }

    [Fact]
    public async Task Name_Matching_Several_Employees_Rejects_The_File()
    {
        var h = new Harness();
        var wang = new[] { h.Add(Person("王某", hire: D(1, 1, 2024))), h.Add(Person("王某", hire: D(1, 1, 2024))) };

        var ex = await Should.ThrowAsync<BusinessException>(() => h.RunAsync(August, Row(1, "900010", "王某"), Row(2, "900011", "赵六")));

        ex.Code.ShouldBe(AttendanceErrorCodes.HrRosterNameMatchesSeveralEmployees);
        ex.Data["Names"]!.ToString()!.ShouldBe("王某（第 1 行）");
        h.ShouldHaveWrittenNoEmployees();
        wang.ShouldAllBe(x => x.ArchiveNo == null);
    }

    [Fact]
    public async Task Rows_Without_Archive_Number_Are_Matched_By_Name_And_Warned_Except_Failed_Ones()
    {
        var h = new Harness();
        var chen = h.Add(Person("陈四", hire: D(1, 1, 2024), archiveNo: "990101"));
        h.Add(Person("王某", hire: D(1, 1, 2024), leave: D(12, 31, 2025)));

        var plan = await h.RunAsync(August, Row(1, null, "陈四"), Row(2, null, "赵六"), Row(3, null, "王某", hire: D(6, 1, 2025)));

        chen.ArchiveNo.ShouldBe("990101");
        h.Inserted.ShouldHaveSingleItem().Name.ShouldBe("赵六");
        h.Inserted[0].ArchiveNo.ShouldBeNull();
        plan.Outcomes.Single(o => o.RowNo == 3).Action.ShouldBe(ImportAction.Failed);
        var warning = plan.Outcomes.Single(o => o.Action == ImportAction.Warning && o.Message!.Contains("没有档案编号"));
        warning.Message!.ShouldContain("赵六");
        warning.Message.ShouldNotContain("王某");
    }

    [Fact]
    public async Task Older_Month_Only_Completes_Spans_And_Never_Rewrites_The_Latest_Master_Data()
    {
        // 九月是最新导入月份：张一、李二在九月花名册上；小李九月之后才建，从没上过花名册；吴八、吴九是早于花名册的存量离职人员
        var h = new Harness { LatestMonth = September };
        var center = h.AddDepartment("中心A");
        h.AddDepartment("部门B", center);
        var zhang = h.Add(Person("张一", hire: D(1, 1, 2025), lastRosterMonth: September));
        zhang.SetTitle("主管");
        zhang.SetRosterProfile("900001", "男", "职员", "工厂甲", "大小周考勤");
        var li = h.Add(Person("李二", hire: D(1, 1, 2025), leave: D(9, 15), lastRosterMonth: September, archiveNo: "900002"));
        var xiaoLi = h.Add(Person("小李", hire: D(1, 1, 2024)));
        var notEmployed = h.Add(Person("吴八", leave: D(6, 10)));
        var missingHire = h.Add(Person("吴九", leave: D(6, 30)));
        var rows = new[]
        {
            Row(1, "800001", "张一", group: "考勤组2", title: "专员", leave: D(6, 20), departments: new[] { "中心Z", "部门Y" }),
            Row(2, "900002", "李二"),
            Row(3, "900005", "小李", title: "经理", leave: D(6, 20), departments: new[] { "中心Z" }),
            Row(4, "900030", "吴八", hire: D(6, 15)),
            Row(5, "900040", "吴九", hire: D(3, 1), leave: D(6, 30)),
            Row(6, "900031", "郑九"),
            Row(7, "900003", "钱三", leave: D(6, 30))
        };

        (await h.DryRunAsync(June, rows)).Changed.ShouldBeEmpty();
        h.ShouldHaveWrittenNoEmployees();
        missingHire.HireDate.ShouldBeNull();

        var plan = await h.RunAsync(June, rows);

        zhang.Title.ShouldBe("主管");
        zhang.RosterGroupName.ShouldBe("大小周考勤");
        zhang.ArchiveNo.ShouldBe("900001");
        zhang.Status.ShouldBe(EmployeeStatus.Active);
        zhang.LeaveDate.ShouldBeNull();
        plan.Members.Single(m => m.EmployeeId == zhang.Id).GroupName.ShouldBe("考勤组2");

        li.Status.ShouldBe(EmployeeStatus.Left);
        li.LeaveDate.ShouldBe(D(9, 15));
        plan.Changed.ShouldNotContain(c => c.EmployeeId == zhang.Id || c.EmployeeId == li.Id);

        xiaoLi.Status.ShouldBe(EmployeeStatus.Left);
        xiaoLi.LeaveDate.ShouldBe(D(6, 20));
        xiaoLi.ArchiveNo.ShouldBe("900005");
        xiaoLi.HireDate.ShouldBe(D(1, 1, 2024));
        xiaoLi.Title.ShouldBeNull();
        xiaoLi.DepartmentIdsInOrder().ShouldBeEmpty();
        plan.Changed.ShouldContain(c => c.EmployeeId == xiaoLi.Id);

        plan.Outcomes.Single(o => o.RowNo == 4).Action.ShouldBe(ImportAction.Updated);
        var mismatch = plan.Outcomes.Single(o => o.Action == ImportAction.Warning && o.Message!.Contains("与系统任职记录不一致，未改动"));
        mismatch.Message!.ShouldContain("吴八（2026-06-15～2026-06-30 系统记为不在职）");
        mismatch.Message!.ShouldNotContain("吴九");
        plan.Changed.ShouldNotContain(c => c.EmployeeId == notEmployed.Id);
        notEmployed.HireDate.ShouldBeNull();
        notEmployed.LeaveDate.ShouldBe(D(6, 10));
        notEmployed.Status.ShouldBe(EmployeeStatus.Left);

        Spans(missingHire).ShouldBe(new (DateOnly?, DateOnly?)[] { (D(3, 1), D(6, 30)) });
        plan.Changed.ShouldContain(c => c.EmployeeId == missingHire.Id);

        h.Inserted.Select(e => e.Name).ShouldBe(new[] { "郑九", "钱三" }, ignoreOrder: true);
        h.Named("钱三").Status.ShouldBe(EmployeeStatus.Left);
        h.Departments.ShouldNotContain(d => d.Name == "中心Z" || d.Name == "部门Y");
    }

    [Fact]
    public async Task Departments_No_Longer_On_The_Latest_Roster_Are_Reported_Not_Deleted()
    {
        var h = new Harness();
        var center = h.AddDepartment("中心A");
        var team = h.AddDepartment("部门B", center);
        var zhang = h.Add(Person("张一", lastRosterMonth: August, archiveNo: "900001"));
        zhang.SetDepartments(new[] { (team.Id, team.Name) }, Guid.NewGuid);

        var plan = await h.RunAsync(August, Row(1, "900001", "张一", departments: new[] { "中心E" }));

        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("不在本次花名册") && o.Message.Contains("部门B"));
        h.Departments.ShouldContain(d => d.Id == team.Id);
        await h.DepartmentRepository.DidNotReceiveWithAnyArgs().DeleteAsync(default(Department)!);
        await h.DepartmentRepository.DidNotReceiveWithAnyArgs().DeleteManyAsync(default(IEnumerable<Department>)!);
    }

    [Fact]
    public async Task Missing_From_A_Same_Month_Reimport_Leaves_The_Day_Before_The_Month_Unless_Hired_Later()
    {
        var h = new Harness();
        var zhang = h.Add(Person("张一", hire: D(1, 1, 2025), lastRosterMonth: August, archiveNo: "900001"));
        var li = h.Add(Person("李二", hire: D(1, 1, 2025), lastRosterMonth: August, archiveNo: "900002"));
        var sun = h.Add(Person("孙四", hire: D(8, 10), lastRosterMonth: August, archiveNo: "900003"));

        var plan = await h.RunAsync(August, Row(1, "900001", "张一"));

        li.Status.ShouldBe(EmployeeStatus.Left);
        li.LeaveDate.ShouldBe(D(7, 31));
        plan.Changed.ShouldContain(c => c.EmployeeId == li.Id);
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("已按离职处理") && o.Message.Contains("2026-07-31"));
        zhang.Status.ShouldBe(EmployeeStatus.Active);
        sun.Status.ShouldBe(EmployeeStatus.Active);
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("未登记离职") && o.Message.Contains("孙四"));
    }

    [Fact]
    public async Task Missing_From_The_Latest_Roster_Leaves_At_The_End_Of_The_Last_Month_They_Were_On_A_Roster()
    {
        var h = new Harness();
        var zhang = h.Add(Person("张一", hire: D(1, 1, 2025), lastRosterMonth: July, archiveNo: "900001"));
        var li = h.Add(Person("李二", hire: D(1, 1, 2025), lastRosterMonth: July, archiveNo: "900002"));
        var neverOnRoster = h.Add(Person("赵六", hire: D(1, 1, 2024)));

        var plan = await h.RunAsync(September, Row(1, "900001", "张一"));

        li.Status.ShouldBe(EmployeeStatus.Left);
        li.LeaveDate.ShouldBe(D(7, 31));
        plan.Changed.ShouldContain(c => c.EmployeeId == li.Id);
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("不在本月花名册，已按离职处理") && o.Message.Contains("2026-07-31"));
        zhang.Status.ShouldBe(EmployeeStatus.Active);

        // 从没上过花名册的人取本月前一天
        neverOnRoster.Status.ShouldBe(EmployeeStatus.Left);
        Spans(neverOnRoster).ShouldBe(new (DateOnly?, DateOnly?)[] { (D(1, 1, 2024), D(8, 31)) });
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("赵六（离职 2026-08-31）"));
    }

    [Fact]
    public async Task Inferred_Leavers_Keep_Their_Date_And_Are_Listed_When_The_Roster_Says_Nothing_Newer()
    {
        var h = new Harness();
        var absent = h.Add(Person("张一", hire: D(1, 1, 2025), lastRosterMonth: September)).TerminateByWeCom(D(9, 10), D(9, 12));
        var listed = h.Add(Person("李二", hire: D(1, 1, 2025), lastRosterMonth: September)).TerminateByWeCom(D(9, 11), D(9, 12));

        var plan = await h.RunAsync(September, Row(1, "900002", "李二"));

        absent.LeaveDate.ShouldBe(D(9, 10));
        listed.LeaveDate.ShouldBe(D(9, 11));
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("张一（暂定离职 2026-09-10）"));
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("李二（暂定离职 2026-09-11）"));
        plan.Changed.ShouldBeEmpty();
    }

    [Fact]
    public async Task Parse_Failures_Stop_Anyone_From_Being_Marked_As_Left()
    {
        var h = new Harness();
        h.Add(Person("张一", hire: D(1, 1, 2025), lastRosterMonth: August, archiveNo: "900001"));
        var li = h.Add(Person("李二", hire: D(1, 1, 2025), lastRosterMonth: August, archiveNo: "900002"));

        var plan = await h.RunAsync(new HrRosterParseResult(new[] { Row(1, "900001", "张一") },
            new[] { new ImportRowError(2, null, "900002", "入职日期无法解析：abc") }), September, dryRun: false);

        li.Status.ShouldBe(EmployeeStatus.Active);
        plan.Changed.ShouldNotContain(c => c.EmployeeId == li.Id);
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("解析失败，本次未处理不在花名册的人员"));
    }

    [Fact]
    public async Task Leavers_Are_Rehired_When_The_Hire_Date_Follows_The_Leave_And_Fail_When_Dates_Do_Not_Fit()   // 情况 4、6
    {
        var h = new Harness();
        var rehired = h.Add(Person("周七", hire: D(1, 1, 2024), leave: D(12, 31, 2025)));
        var conflict = h.Add(Person("周八", hire: D(1, 1, 2024), leave: D(12, 31, 2025)));
        var active = h.Add(Person("周九", hire: D(1, 1, 2024), leave: D(3, 31)));
        active.Rehire(D(8, 1));

        var plan = await h.RunAsync(September,
            Row(1, "900020", "周七", hire: D(9, 1)),
            Row(2, "900021", "周八", hire: D(6, 1, 2025)),
            Row(3, "900022", "周九", hire: D(1, 1, 2024), leave: D(3, 31)));

        h.Inserted.ShouldBeEmpty();
        rehired.Status.ShouldBe(EmployeeStatus.Active);
        rehired.LeaveDate.ShouldBeNull();
        rehired.HireDate.ShouldBe(D(9, 1));
        rehired.ArchiveNo.ShouldBe("900020");
        Spans(rehired).ShouldBe(new (DateOnly?, DateOnly?)[] { (D(1, 1, 2024), D(12, 31, 2025)), (D(9, 1), null) });
        plan.Changed.ShouldContain(c => c.EmployeeId == rehired.Id);
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("周七（上次离职 2025-12-31）"));

        var failed = plan.Outcomes.Single(o => o.RowNo == 2);
        failed.Action.ShouldBe(ImportAction.Failed);
        plan.Members.Select(m => m.EmployeeId).ShouldBe(new[] { rehired.Id });
        conflict.ArchiveNo.ShouldBeNull();
        conflict.Status.ShouldBe(EmployeeStatus.Left);
        Spans(conflict).ShouldBe(new (DateOnly?, DateOnly?)[] { (D(1, 1, 2024), D(12, 31, 2025)) });

        // 在职的人行对不上也只报失败，不能因为「本行没处理」被当成不在花名册判离职
        plan.Outcomes.Single(o => o.RowNo == 3).Action.ShouldBe(ImportAction.Failed);
        plan.Changed.ShouldNotContain(c => c.EmployeeId == active.Id);
        active.Status.ShouldBe(EmployeeStatus.Active);
        Spans(active).ShouldBe(new (DateOnly?, DateOnly?)[] { (D(1, 1, 2024), D(3, 31)), (D(8, 1), null) });
    }

    [Fact]
    public async Task Duplicate_Entry_Is_Treated_As_Leaving_And_Reported()   // 情况 9
    {
        var h = new Harness();
        var zhang = h.Add(Person("张一", hire: D(1, 1, 2024), lastRosterMonth: August, archiveNo: "900001"));

        var plan = await h.RunAsync(September,
            Row(1, "900001", "张一", hire: D(1, 1, 2024)),
            Row(2, "900001", "张一", hire: D(1, 1, 2024), leave: D(9, 20)));

        zhang.Status.ShouldBe(EmployeeStatus.Left);
        zhang.LeaveDate.ShouldBe(D(9, 20));
        zhang.Employments.ShouldHaveSingleItem();
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("已合并") && o.Message.Contains("张一（第 1、2 行）"));
        plan.Outcomes.Single(o => o.RowNo == 1).Message!.ShouldContain("第 2 行");
    }

    [Fact]
    public async Task Marked_Pay_Type_Overwrites_The_Existing_Value_And_Labor_Entity_Is_Written()
    {
        var h = new Harness();
        h.Add(Person("周一", hire: D(1, 1, 2025), lastRosterMonth: July).SetPayType(PayType.Piece));

        await h.RunAsync(August, Row(1, "900401", "周一") with
        {
            PayMark = new HrRosterPayMark(PayMarkState.Marked, PayType.GeneralHourly), LaborEntity = "甲公司", HasLaborEntityColumn = true
        });

        h.Named("周一").PayType.ShouldBe(PayType.GeneralHourly);
        h.Named("周一").LaborEntity.ShouldBe("甲公司");
    }

    [Fact]
    public async Task Ambiguous_Pay_Mark_Keeps_The_Old_Value_And_Warns_With_The_Name()
    {
        var h = new Harness();
        h.Add(Person("周二", hire: D(1, 1, 2025), lastRosterMonth: July).SetPayType(PayType.Hourly));

        var plan = await h.RunAsync(August, Row(1, "900402", "周二") with { PayMark = new HrRosterPayMark(PayMarkState.Ambiguous, null) });

        h.Named("周二").PayType.ShouldBe(PayType.Hourly);
        plan.Outcomes.Single(o => o.Action == ImportAction.Warning && o.Message!.Contains("多种计薪方式")).Message!.ShouldContain("周二");
    }

    [Fact]
    public async Task Roster_Without_Pay_Columns_Leaves_Pay_Type_And_Labor_Entity_Untouched()
    {
        var h = new Harness();
        h.Add(Person("周三", hire: D(1, 1, 2025), lastRosterMonth: July).SetPayType(PayType.Piece).SetLaborEntity("甲公司"));

        var plan = await h.RunAsync(August, Row(1, "900403", "周三"));

        h.Named("周三").PayType.ShouldBe(PayType.Piece);
        h.Named("周三").LaborEntity.ShouldBe("甲公司");
        plan.Outcomes.ShouldNotContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("计薪方式"));
    }

    [Fact]
    public async Task Unmarked_Pay_Mark_Clears_The_Pay_Type_And_Warns_With_The_Name()
    {
        var h = new Harness();
        h.Add(Person("周四", hire: D(1, 1, 2025), lastRosterMonth: July).SetPayType(PayType.Hourly));

        var plan = await h.RunAsync(August, Row(1, "900404", "周四") with { PayMark = new HrRosterPayMark(PayMarkState.Unmarked, null) });

        h.Named("周四").PayType.ShouldBeNull();
        plan.Outcomes.Single(o => o.Action == ImportAction.Warning && o.Message!.Contains("没有标计薪方式")).Message!.ShouldContain("周四");
    }

    /// <summary>仓储替身背后是内存列表：员工与部门是同一批实例，导入器改了什么就能直接在实例上看到；插入的会进列表，供同一夹具上的下一次导入读到。</summary>
    private sealed class Harness
    {
        public List<Employee> Employees { get; } = new();
        public List<Department> Departments { get; } = new();
        public List<Employee> Inserted { get; } = new();
        public string? Root { get; set; }
        public DateOnly? LatestMonth { get; set; }
        public IEmployeeRepository EmployeeRepository { get; } = Substitute.For<IEmployeeRepository>();
        public IDepartmentRepository DepartmentRepository { get; } = Substitute.For<IDepartmentRepository>();

        public Harness()
        {
            EmployeeRepository.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => Employees.ToList());
            EmployeeRepository.NameExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(c => Employees.Any(e => e.Name == c.Arg<string>()));
            _ = EmployeeRepository.InsertManyAsync(Arg.Do<IEnumerable<Employee>>(rows =>
            {
                var list = rows.ToList();
                Inserted.AddRange(list);
                Employees.AddRange(list);
            }), Arg.Any<bool>(), Arg.Any<CancellationToken>());

            DepartmentRepository.GetListAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => Departments.ToList());
            _ = DepartmentRepository.InsertManyAsync(Arg.Do<IEnumerable<Department>>(rows => Departments.AddRange(rows)), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        }

        public Employee Add(Employee e)
        {
            Employees.Add(e);
            return e;
        }

        public Department AddDepartment(string name, Department? parent = null)
        {
            var d = new Department(Guid.NewGuid(), name, parent?.Id);
            Departments.Add(d);
            return d;
        }

        public Employee Named(string name) => Employees.Single(e => e.Name == name);
        public Dictionary<Guid, Department> DepartmentsById() => Departments.ToDictionary(d => d.Id);
        public string PathOf(string name) => string.Join("/", DepartmentPathText.Path(Named(name).DepartmentIdsInOrder().Single(), DepartmentsById()));

        public void ShouldHaveWrittenNoEmployees()
        {
            EmployeeRepository.DidNotReceiveWithAnyArgs().InsertManyAsync(default!);
            EmployeeRepository.DidNotReceiveWithAnyArgs().UpdateManyAsync(default!);
        }

        public Task<HrRosterImportPlan> RunAsync(DateOnly month, params HrRosterRow[] rows)
            => RunAsync(new HrRosterParseResult(rows, Array.Empty<ImportRowError>()), month, dryRun: false);

        public Task<HrRosterImportPlan> DryRunAsync(DateOnly month, params HrRosterRow[] rows)
            => RunAsync(new HrRosterParseResult(rows, Array.Empty<ImportRowError>()), month, dryRun: true);

        public Task<HrRosterImportPlan> RunAsync(HrRosterParseResult parsed, DateOnly month, bool dryRun)
            => BuildImporter().RunAsync(parsed, month, dryRun);

        private HrRosterImporter BuildImporter()
        {
            var batches = Substitute.For<IImportBatchRepository>();
            batches.FindLatestHrRosterMonthAsync(Arg.Any<CancellationToken>()).Returns(LatestMonth);

            var timeZone = Substitute.For<ITenantTimeZoneProvider>();
            timeZone.GetAsync().Returns(TimeZoneInfo.Utc);

            var settings = Substitute.For<ISettingProvider>();
            settings.GetOrNullAsync(AttendanceSettings.ImportHrRosterRootDepartment).Returns(Root);

            var rules = Substitute.For<IAssignmentRuleRepository>();
            rules.GetListByDepartmentIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(new List<AssignmentRule>());
            var tagMembers = Substitute.For<IEmployeeTagMemberRepository>();
            tagMembers.GetListByDepartmentsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(new List<EmployeeTagMember>());

            var manager = new EmployeeManager(EmployeeRepository);
            var paths = new DepartmentPathResolver(DepartmentRepository);
            var stale = new StaleDepartmentReporter(DepartmentRepository, rules, Substitute.For<IEmployeeTagRepository>(), tagMembers);
            var importer = new HrRosterImporter(EmployeeRepository, manager, paths, DepartmentRepository, batches, timeZone, stale, settings);

            // 手工 new 出来的领域服务没有走容器的属性注入，Clock、CurrentTenant 要补上
            var clock = Substitute.For<IClock>();
            clock.Now.Returns(new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc));
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(clock);
            services.AddSingleton(Substitute.For<ICurrentTenant>());
            var lazy = new AbpLazyServiceProvider(services.BuildServiceProvider());
            importer.LazyServiceProvider = lazy;
            manager.LazyServiceProvider = lazy;
            paths.LazyServiceProvider = lazy;
            stale.LazyServiceProvider = lazy;
            return importer;
        }
    }
}
