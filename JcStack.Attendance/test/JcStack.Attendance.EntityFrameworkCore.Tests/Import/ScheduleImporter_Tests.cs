using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class ScheduleImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private const string Account = "E001";
    private const string GroupCode = "AG-IMP";
    private const string GroupName = "导入测试组";
    private const string ShiftCode = "DAY";
    private const string ShiftName = "白班";

    private readonly ScheduleImporter _importer;
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IScheduleOverrideRepository _overrides;

    public ScheduleImporter_Tests()
    {
        _importer = GetRequiredService<ScheduleImporter>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        _overrides = GetRequiredService<IScheduleOverrideRepository>();
    }

    private static Dictionary<string, object?> Row(string? account, string from, string to, string? group = null, string? shift = null, string? remark = null, string? swapRest = null)
        => new()
        {
            [ScheduleTemplateFormat.ColSwapRest] = swapRest,
            [ScheduleTemplateFormat.ColAccount] = account,
            [ScheduleTemplateFormat.ColFrom] = from,
            [ScheduleTemplateFormat.ColTo] = to,
            [ScheduleTemplateFormat.ColGroup] = group,
            [ScheduleTemplateFormat.ColShift] = shift,
            [ScheduleTemplateFormat.ColRemark] = remark
        };

    private async Task<Guid> SeedEmployeeAsync()
    {
        var employee = new Employee(Guid.NewGuid(), null, Account);
        employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, Account);
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(employee, autoSave: true));
        return employee.Id;
    }

    private async Task<(Guid ShiftId, Guid GroupId)> SeedPolicyAsync()
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = ShiftCode, Name = ShiftName, Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = GroupCode, Name = GroupName,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules =
            {
                new() { Category = DayKindCategory.Workday, Multiplier = 1m },
                new() { Category = DayKindCategory.RestDay, Multiplier = 1m },
                new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m }
            }
        });
        return (shift.Id, group.Id);
    }

    private async Task<ScheduleImportPlan> RunAsync(Guid batchId, params Dictionary<string, object?>[] rows)
    {
        using var stream = TemplateWorkbook.Build(ScheduleTemplateFormat.Sheet, rows);
        var parsed = new ScheduleTemplateFormat().Parse(new MiniExcelWeComFileReader(), stream);
        return await WithUnitOfWorkAsync(async () =>
        {
            var plan = await _importer.PlanAsync(parsed, batchId);
            await _importer.ApplyAsync(plan);
            return plan;
        });
    }

    [Fact]
    public async Task Group_Rows_Become_Manual_Assignments_And_Shift_Rows_Become_Daily_Overrides()
    {
        var employeeId = await SeedEmployeeAsync();
        var (shiftId, groupId) = await SeedPolicyAsync();
        var batchId = Guid.NewGuid();

        var plan = await RunAsync(batchId,
            Row(Account, "2026-09-01", "2026-09-30", group: GroupName),
            Row(Account, "2026-10-01", "2026-10-03", shift: ShiftCode, remark: "顶班"),
            Row(Account, "2026-10-05", "2026-10-06", shift: ScheduleTemplateFormat.RestDayText));

        plan.Count(ImportAction.Created).ShouldBe(3);
        plan.DataFrom.ShouldBe(new DateOnly(2026, 9, 1)); plan.DataTo.ShouldBe(new DateOnly(2026, 10, 6));
        plan.AffectedEmployeeIds.ShouldBe(new[] { employeeId });

        var assignment = (await WithUnitOfWorkAsync(() => _assignments.GetListByBatchAsync(batchId))).ShouldHaveSingleItem();
        assignment.EmployeeId.ShouldBe(employeeId);
        assignment.AttendanceGroupId.ShouldBe(groupId);
        assignment.Source.ShouldBe(AssignmentSource.Manual);
        assignment.RuleId.ShouldBeNull();
        assignment.EffectiveDate.ShouldBe(new DateOnly(2026, 9, 1));
        assignment.ExpiryDate.ShouldBe(new DateOnly(2026, 9, 30));

        var written = (await WithUnitOfWorkAsync(() => _overrides.GetListByBatchAsync(batchId))).OrderBy(o => o.Date).ToList();
        written.Count.ShouldBe(5);
        written.Take(3).ShouldAllBe(o => o.Kind == ScheduleOverrideKind.ScheduledWorkday && o.ShiftId == shiftId && o.Reason == "顶班");
        written.Skip(3).ShouldAllBe(o => o.Kind == ScheduleOverrideKind.RestDay && o.ShiftId == null);
        written.ShouldAllBe(o => o.Scope == ScheduleOverrideScope.Employee && o.TargetId == employeeId);
    }

    [Fact]
    public async Task Should_Fail_Malformed_Rows_And_Unknown_Accounts_Groups_Or_Shifts()
    {
        await SeedEmployeeAsync();
        await SeedPolicyAsync();
        var from = new DateOnly(2026, 1, 1);
        var tooLong = from.AddDays(AttendanceConsts.MaxScheduleImportRowDays);

        var plan = await RunAsync(Guid.NewGuid(),
            Row(Account, "2026-09-01", "2026-09-02"),
            Row(Account, "2026-09-03", "2026-09-04", group: GroupCode, shift: ShiftCode),
            Row(Account, from.ToString("yyyy-MM-dd"), tooLong.ToString("yyyy-MM-dd"), group: GroupCode),
            Row("E404", "2026-09-01", "2026-09-02", group: GroupCode),
            Row(Account, "2026-09-01", "2026-09-02", group: "不存在的组"),
            Row(Account, "2026-09-03", "2026-09-04", shift: "不存在的班"));

        plan.Outcomes.ShouldAllBe(o => o.Action == ImportAction.Failed);
        var messages = plan.Outcomes.Select(o => o.Message!).ToList();
        messages.Count.ShouldBe(6);
        messages.Take(2).ShouldAllBe(m => m.Contains(ScheduleTemplateFormat.ColGroup) && m.Contains(ScheduleTemplateFormat.ColShift));
        messages[2].ShouldContain($"{AttendanceConsts.MaxScheduleImportRowDays} 天");
        messages.Skip(3).ShouldBe(new[] { "账号未建档", "考勤组「不存在的组」不存在或已停用", "班次「不存在的班」不存在" });
    }

    [Fact]
    public async Task Should_Fail_Rows_Overlapping_An_Existing_Manual_Assignment_Or_Overrides()
    {
        var employeeId = await SeedEmployeeAsync();
        var (_, groupId) = await SeedPolicyAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            await _assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, employeeId, groupId, new DateOnly(2026, 9, 20), null, AssignmentSource.Manual, null), autoSave: true);
            await _overrides.InsertAsync(new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, new DateOnly(2026, 10, 2), ScheduleOverrideKind.RestDay, null, null), autoSave: true);
        });

        var plan = await RunAsync(Guid.NewGuid(),
            Row(Account, "2026-09-01", "2026-09-30", group: GroupCode),
            Row(Account, "2026-10-01", "2026-10-03", shift: ShiftName));

        plan.Outcomes.Count.ShouldBe(2);
        plan.Outcomes.ShouldAllBe(o => o.Action == ImportAction.Failed);
        plan.Outcomes[0].Message!.ShouldContain("2026-09-20");
        plan.AssignmentsToInsert.ShouldBeEmpty();
        plan.OverridesToInsert.ShouldBeEmpty();
    }

    private async Task<Guid> SeedAssignedEmployeeAsync()
    {
        var employeeId = await SeedEmployeeAsync();
        var (_, groupId) = await SeedPolicyAsync();
        await WithUnitOfWorkAsync(() => _assignments.InsertAsync(
            new EmployeeAssignment(Guid.NewGuid(), null, employeeId, groupId, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null), autoSave: true));
        return employeeId;
    }

    /// <summary>调班一行写两天：周六「上班」随考勤组不带班次，对调的周一写成休息，备注相同；导入区间延到对调日。</summary>
    [Fact]
    public async Task A_Swap_Row_Writes_A_Follow_Group_Workday_And_A_Rest_Day()
    {
        var employeeId = await SeedAssignedEmployeeAsync();
        var batchId = Guid.NewGuid();

        var plan = await RunAsync(batchId,
            Row(Account, "2026-10-10", "2026-10-10", shift: ScheduleTemplateFormat.WorkdayText, remark: "周六换周一", swapRest: "2026-10-12"));

        plan.Count(ImportAction.Created).ShouldBe(1);
        plan.DataTo.ShouldBe(new DateOnly(2026, 10, 12));
        var written = (await WithUnitOfWorkAsync(() => _overrides.GetListByBatchAsync(batchId))).OrderBy(o => o.Date)
            .Select(o => (o.Date, o.Kind, o.ShiftId, o.Reason)).ToList();
        written.ShouldBe(new[]
        {
            (new DateOnly(2026, 10, 10), ScheduleOverrideKind.ScheduledWorkday, (Guid?)null, (string?)"周六换周一"),
            (new DateOnly(2026, 10, 12), ScheduleOverrideKind.RestDay, (Guid?)null, (string?)"周六换周一")
        });
        written.Count.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _overrides.GetListInRangeAsync(new[] { employeeId }, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)))).Count.ShouldBe(2);
    }

    /// <summary>调班行不成立时整行失败、一条不写：班次填休息、一行多天、配考勤组、两天原本都上班、对调日已有覆盖、对调日不在职。</summary>
    [Fact]
    public async Task Invalid_Swap_Rows_Fail_Whole()
    {
        var employeeId = await SeedAssignedEmployeeAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            await _overrides.InsertAsync(new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, new DateOnly(2026, 10, 19), ScheduleOverrideKind.ScheduledWorkday, null, null), autoSave: true);
            var employee = await _employees.GetAsync(employeeId);
            await _employees.UpdateAsync(employee.CorrectHireDate(new DateOnly(2026, 1, 1)).Terminate(new DateOnly(2026, 10, 31)), autoSave: true);
        });

        var plan = await RunAsync(Guid.NewGuid(),
            Row(Account, "2026-10-10", "2026-10-10", shift: ScheduleTemplateFormat.RestDayText, swapRest: "2026-10-12"),
            Row(Account, "2026-10-10", "2026-10-11", shift: ScheduleTemplateFormat.WorkdayText, swapRest: "2026-10-12"),
            Row(Account, "2026-10-10", "2026-10-10", group: GroupCode, swapRest: "2026-10-12"),
            Row(Account, "2026-10-13", "2026-10-13", shift: ScheduleTemplateFormat.WorkdayText, swapRest: "2026-10-14"),
            Row(Account, "2026-10-17", "2026-10-17", shift: ScheduleTemplateFormat.WorkdayText, swapRest: "2026-10-19"),
            Row(Account, "2026-10-24", "2026-10-24", shift: ScheduleTemplateFormat.WorkdayText, swapRest: "2026-11-02"),
            Row(Account, "2026-10-24", "2026-10-24", shift: ScheduleTemplateFormat.WorkdayText, swapRest: "不是日期"));

        plan.Outcomes.Count.ShouldBe(7);
        plan.Outcomes.ShouldAllBe(o => o.Action == ImportAction.Failed);
        plan.Outcomes.Single(o => o.Message!.Contains("不符合")).Message!.ShouldContain("2026-10-13");
        plan.Outcomes.Single(o => o.Message!.Contains("不在职")).Message!.ShouldContain("2026-11-02");
        plan.Outcomes.ShouldContain(o => o.Message!.Contains("已有排班覆盖"));
        plan.OverridesToInsert.ShouldBeEmpty();
        plan.AssignmentsToInsert.ShouldBeEmpty();
    }
}
