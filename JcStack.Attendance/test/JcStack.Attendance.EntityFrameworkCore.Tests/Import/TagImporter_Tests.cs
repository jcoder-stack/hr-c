using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Shouldly;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Import;

public class TagImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly TagImporter _importer;
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeTagRepository _tags;
    private readonly IEmployeeTagMemberRepository _members;
    private readonly IDepartmentRepository _departments;
    private readonly IAssignmentRuleRepository _rules;

    public TagImporter_Tests()
    {
        _importer = GetRequiredService<TagImporter>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _tags = GetRequiredService<IEmployeeTagRepository>();
        _members = GetRequiredService<IEmployeeTagMemberRepository>();
        _departments = GetRequiredService<IDepartmentRepository>();
        _rules = GetRequiredService<IAssignmentRuleRepository>();
    }

    private async Task<Guid> SeedEmployeeAsync(string account, Department? department = null)
    {
        var e = new Employee(Guid.NewGuid(), null, account);
        if (department != null) e.SetDepartment(department.Id, department.Name, Guid.NewGuid);
        e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        e.CorrectHireDate(new DateOnly(2025, 3, 1));
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(e, autoSave: true));
        return e.Id;
    }

    private async Task<Guid> SeedTagAsync(string name, TagSource source, bool active = true, params Guid[] employeeIds)
    {
        var tag = new EmployeeTag(Guid.NewGuid(), null, name, source).SetActive(active);
        await WithUnitOfWorkAsync(async () =>
        {
            await _tags.InsertAsync(tag, autoSave: true);
            foreach (var id in employeeIds)
                await _members.InsertAsync(EmployeeTagMember.ForEmployee(Guid.NewGuid(), null, tag.Id, id), autoSave: true);
        });
        return tag.Id;
    }

    private static TagRow Member(int rowNo, string account, string tag) => new(rowNo, TagMemberType.Employee, account, tag);

    private Task<TagImportPlan> RunAsync(bool dryRun, params TagRow[] rows)
        => WithUnitOfWorkAsync(() => _importer.RunAsync(new TagParseResult(rows, []), dryRun));

    private Task SeedTagRuleAsync(Guid tagId, DateOnly? expiry = null)
        => WithUnitOfWorkAsync(() => _rules.InsertAsync(AssignmentRule.ForTag(Guid.NewGuid(), null, Guid.NewGuid(), tagId,
            expiry?.AddDays(-30) ?? new DateOnly(2026, 1, 1), expiry, priority: 0), autoSave: true));

    private async Task<DateOnly> TodayAsync()
        => LocalTime.ToLocalDate(GetRequiredService<IClock>().Now, await GetRequiredService<ITenantTimeZoneProvider>().GetAsync());

    private Task<EmployeeTag?> FindTagAsync(string name)
        => WithUnitOfWorkAsync(async () => (await _tags.GetListByKeywordAsync(null)).SingleOrDefault(t => t.Name == name));

    private Task<List<Guid>> MemberIdsAsync(Guid tagId)
        => WithUnitOfWorkAsync(async () => (await _members.GetListByTagAsync(tagId)).Select(m => m.EmployeeId).OfType<Guid>().OrderBy(x => x).ToList());

    [Fact]
    public async Task Should_Create_WeCom_Tags_And_Skip_Unknown_Accounts_Department_Rows_And_Repeated_Pairs()
    {
        var u001 = await SeedEmployeeAsync("u001");

        var plan = await RunAsync(false,
            Member(2, "u001", "考勤组A"),
            Member(3, "u404", "考勤组A"),
            new TagRow(4, TagMemberType.Department, "7", "考勤组B"),
            Member(5, "u001", "考勤组A"),
            Member(6, "u001", "考勤组A"), Member(6, "u001", "考勤组C"));

        var a = (await FindTagAsync("考勤组A"))!;
        a.Source.ShouldBe(TagSource.WeCom);
        a.ExternalTagId.ShouldBeNull();
        (await MemberIdsAsync(a.Id)).ShouldBe(new[] { u001 });
        // 只有部门成员的标签在企微里还在，照样建出来
        (await FindTagAsync("考勤组B")).ShouldNotBeNull();
        plan.Outcomes.Single(o => o.RowNo == 2).Action.ShouldBe(ImportAction.Updated);
        plan.Outcomes.Single(o => o.RowNo == 3).SkipReason.ShouldBe(ImportSkipReason.AccountNotInRoster);
        plan.Outcomes.Single(o => o.RowNo == 4).SkipReason.ShouldBe(ImportSkipReason.UnsupportedTagMemberType);
        plan.ReconcileEmployeeIds.ShouldBe(new[] { u001 });

        var duplicate = plan.Outcomes.Single(o => o.RowNo == 5);
        duplicate.Action.ShouldBe(ImportAction.Skipped);
        duplicate.SkipReason.ShouldBe(ImportSkipReason.DuplicateInFile);
        duplicate.Message.ShouldBe("与第 2 行重复");
        duplicate.ForceReport.ShouldBeFalse();
        // 拆出的两个标签里，A 已被第 2 行认领，C 是这一行新加的
        var split = plan.Outcomes.Single(o => o.RowNo == 6);
        split.Action.ShouldBe(ImportAction.Updated);
        split.ExternalRecordId.ShouldBe("考勤组A；考勤组C");
    }

    [Fact]
    public async Task Should_Adopt_A_Same_Name_Manual_Tag_And_Report_Every_Removed_Member()
    {
        var u001 = await SeedEmployeeAsync("u001");
        var u002 = await SeedEmployeeAsync("u002");
        var department = new Department(Guid.NewGuid(), "部门D");
        await WithUnitOfWorkAsync(() => _departments.InsertAsync(department, autoSave: true));
        var u003 = await SeedEmployeeAsync("u003", department);
        var tagId = await SeedTagAsync("考勤组A", TagSource.Manual, true, u002);
        await WithUnitOfWorkAsync(() => _members.InsertAsync(EmployeeTagMember.ForDepartment(Guid.NewGuid(), null, tagId, department.Id, false), autoSave: true));
        // 已过期的规则不再管人，不妨碍接管
        await SeedTagRuleAsync(tagId, expiry: (await TodayAsync()).AddDays(-1));

        var plan = await RunAsync(false, Member(2, "u001", "考勤组A"));

        (await FindTagAsync("考勤组A"))!.Source.ShouldBe(TagSource.WeCom);
        (await WithUnitOfWorkAsync(() => _members.GetListByTagAsync(tagId))).ShouldHaveSingleItem().EmployeeId.ShouldBe(u001);
        plan.Outcomes.ShouldContain(o => o.ExternalRecordId == "考勤组A" && o.Message!.Contains("接管同名手工标签"));
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.EmployeeExternalId == "u002" && o.Message == "接管后不在企微标签中，移出");
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.Message!.Contains("部门成员"));
        plan.ReconcileEmployeeIds.ShouldContain(u001);
        plan.ReconcileEmployeeIds.ShouldContain(u002);
        plan.ReconcileEmployeeIds.ShouldContain(u003);
    }

    [Fact]
    public async Task Should_Deactivate_Missing_WeCom_Tags_Reactivate_Returning_Ones_And_Leave_Manual_Tags_Alone()
    {
        var u001 = await SeedEmployeeAsync("u001");
        var gone = await SeedTagAsync("旧企微标签", TagSource.WeCom, true, u001);
        var manual = await SeedTagAsync("手工标签", TagSource.Manual, true, u001);
        var back = await SeedTagAsync("考勤组A", TagSource.WeCom, active: false);
        await SeedTagRuleAsync(gone, expiry: (await TodayAsync()).AddDays(-1));

        var plan = await RunAsync(false, Member(2, "u001", "考勤组A"));

        (await FindTagAsync("旧企微标签"))!.IsActive.ShouldBeFalse();
        (await MemberIdsAsync(gone)).ShouldBeEmpty();
        (await FindTagAsync("手工标签"))!.IsActive.ShouldBeTrue();
        (await MemberIdsAsync(manual)).ShouldBe(new[] { u001 });
        (await FindTagAsync("考勤组A"))!.IsActive.ShouldBeTrue();
        (await MemberIdsAsync(back)).ShouldBe(new[] { u001 });
        plan.Outcomes.ShouldContain(o => o.ExternalRecordId == "旧企微标签" && o.Message!.Contains("停用")
                                         && o.Message.Contains("名下 1 条标签规则的分配将随成员变化调整"));
        plan.Outcomes.ShouldNotContain(o => o.ExternalRecordId == "手工标签");
        plan.ReconcileEmployeeIds.ShouldContain(u001);
    }

    [Fact]
    public async Task Should_Not_Deactivate_Any_WeCom_Tag_When_The_File_Has_Parse_Errors()
    {
        var u001 = await SeedEmployeeAsync("u001");
        var kept = await SeedTagAsync("旧企微标签", TagSource.WeCom, true, u001);

        var plan = await WithUnitOfWorkAsync(() => _importer.RunAsync(
            new TagParseResult([Member(2, "u001", "考勤组A")], [new ImportRowError(3, null, null, "无法识别的行")]), false));

        (await FindTagAsync("旧企微标签"))!.IsActive.ShouldBeTrue();
        (await MemberIdsAsync(kept)).ShouldBe(new[] { u001 });
        plan.Outcomes.ShouldContain(o => o.Action == ImportAction.Warning && o.RowNo == 0 && o.ExternalRecordId == null
                                         && o.Message == "文件有无法解析的行或没有可识别的标签行，本次不停用任何企微标签");
    }

    [Fact]
    public async Task Should_Replace_Members_Of_An_Existing_WeCom_Tag_And_Report_No_Change_The_Second_Time()
    {
        var u001 = await SeedEmployeeAsync("u001");
        var u002 = await SeedEmployeeAsync("u002");
        var tagId = await SeedTagAsync("考勤组A", TagSource.WeCom, true, u001);

        var plan = await RunAsync(false, Member(2, "u002", "考勤组A"));

        (await MemberIdsAsync(tagId)).ShouldBe(new[] { u002 });
        plan.Outcomes.ShouldContain(o => o.ExternalRecordId == "考勤组A" && o.Message!.Contains("成员 +1 / −1"));
        plan.ReconcileEmployeeIds.OrderBy(x => x).ShouldBe(new[] { u001, u002 }.OrderBy(x => x));

        var again = await RunAsync(false, Member(2, "u002", "考勤组A"));

        again.Outcomes.ShouldHaveSingleItem().SkipReason.ShouldBe(ImportSkipReason.NoChange);
        again.ReconcileEmployeeIds.ShouldBeEmpty();
    }

    [Fact]
    public async Task Dry_Run_Reports_The_Same_Changes_Without_Writing()
    {
        var u001 = await SeedEmployeeAsync("u001");
        var manual = await SeedTagAsync("考勤组A", TagSource.Manual);
        var gone = await SeedTagAsync("旧企微标签", TagSource.WeCom, true, u001);

        var plan = await RunAsync(true, Member(2, "u001", "考勤组A"), Member(3, "u001", "考勤组B"));

        plan.Outcomes.Count(o => o.RowNo == 0).ShouldBe(3);
        (await FindTagAsync("考勤组A"))!.Source.ShouldBe(TagSource.Manual);
        (await MemberIdsAsync(manual)).ShouldBeEmpty();
        (await FindTagAsync("考勤组B")).ShouldBeNull();
        (await FindTagAsync("旧企微标签"))!.IsActive.ShouldBeTrue();
        (await MemberIdsAsync(gone)).ShouldBe(new[] { u001 });
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Missing_WeCom_Tag_With_Live_Rules_Is_Kept_As_Is(bool dryRun)
    {
        var u001 = await SeedEmployeeAsync("u001");
        var live = await SeedTagAsync("在用标签", TagSource.WeCom, true, u001);
        await SeedTagRuleAsync(live);
        await SeedTagRuleAsync(live, expiry: await TodayAsync());
        await SeedTagRuleAsync(live, expiry: (await TodayAsync()).AddDays(-1));
        var unused = await SeedTagAsync("无规则标签", TagSource.WeCom, true, u001);

        var plan = await RunAsync(dryRun, Member(2, "u001", "考勤组A"));

        plan.Outcomes.ShouldContain(o => o.ExternalRecordId == "在用标签"
            && o.Message == "企微里已没有标签 在用标签，但仍有 2 条生效中的规则指向它，本次保留原样；请先把规则改指向别的标签或设好失效日，再重导");
        plan.Outcomes.ShouldNotContain(o => o.ExternalRecordId == "在用标签" && o.Message!.Contains("停用"));
        plan.Outcomes.ShouldContain(o => o.ExternalRecordId == "无规则标签" && o.Message!.StartsWith("文件中没有此标签：停用并清空 1 条成员"));
        (await FindTagAsync("在用标签"))!.IsActive.ShouldBeTrue();
        (await MemberIdsAsync(live)).ShouldBe(new[] { u001 });
        (await FindTagAsync("无规则标签"))!.IsActive.ShouldBe(dryRun);
        (await MemberIdsAsync(unused)).Count.ShouldBe(dryRun ? 1 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Same_Name_Manual_Tag_With_Live_Rules_Is_Not_Adopted(bool dryRun)
    {
        // 接管会按文件替换成员、移除部门成员行，还在用的规则就悄悄换了一批人
        var u001 = await SeedEmployeeAsync("u001");
        var u002 = await SeedEmployeeAsync("u002");
        var department = new Department(Guid.NewGuid(), "部门D");
        await WithUnitOfWorkAsync(() => _departments.InsertAsync(department, autoSave: true));
        var tagId = await SeedTagAsync("考勤组A", TagSource.Manual, true, u002);
        await WithUnitOfWorkAsync(() => _members.InsertAsync(EmployeeTagMember.ForDepartment(Guid.NewGuid(), null, tagId, department.Id, false), autoSave: true));
        await SeedTagRuleAsync(tagId);

        var plan = await RunAsync(dryRun, Member(2, "u001", "考勤组A"));

        (await FindTagAsync("考勤组A"))!.Source.ShouldBe(TagSource.Manual);
        var members = await WithUnitOfWorkAsync(() => _members.GetListByTagAsync(tagId));
        members.Count.ShouldBe(2);
        members.ShouldContain(m => m.EmployeeId == u002);
        members.ShouldContain(m => m.DepartmentId == department.Id);
        plan.Outcomes.ShouldContain(o => o.ExternalRecordId == "考勤组A"
            && o.Message == "手工标签 考勤组A 与企微标签同名，但仍有 1 条生效中的规则在用，本次不接管；请先处理这些规则，或把手工标签改名后再导入");
        plan.Outcomes.ShouldNotContain(o => o.Message != null && (o.Message.Contains("移出") || o.Message.Contains("接管同名手工标签")));
        plan.Outcomes.Single(o => o.RowNo == 2).SkipReason.ShouldBe(ImportSkipReason.ManualTagNotAdopted);
        plan.ReconcileEmployeeIds.ShouldNotContain(u001);
    }

    [Fact]
    public async Task A_Row_That_Updates_One_Tag_Still_Reports_The_Tag_Not_Adopted()
    {
        await SeedEmployeeAsync("u001");
        var manual = await SeedTagAsync("夜班", TagSource.Manual, true);
        await SeedTagRuleAsync(manual);

        var plan = await RunAsync(true, Member(2, "u001", "夜班"), Member(2, "u001", "考勤组A"));

        var row = plan.Outcomes.Single(o => o.RowNo == 2);
        row.Action.ShouldBe(ImportAction.Updated);
        row.Message.ShouldBe("标签 夜班 未导入：与仍有生效规则的手工标签同名，本次不接管");
        row.ForceReport.ShouldBeTrue();
    }
}
