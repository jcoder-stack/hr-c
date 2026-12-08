using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniExcelLibs;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Content;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Security.Claims;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public abstract class OvertimeMachineTestBase : AttendanceEntityFrameworkCoreTestBase
{
    protected static readonly Guid A = AttendanceTestData.EmployeeAId, B = AttendanceTestData.EmployeeBId;
    protected static readonly DateOnly From = new(2026, 11, 1), To = new(2026, 11, 30);
    protected static readonly TimeSpan Start = new(19, 0, 0), Cutoff = new(5, 0, 0);

    protected IOvertimeMachineAppService Service => GetRequiredService<IOvertimeMachineAppService>();

    protected async Task<Guid> GroupAsync(string name)
    {
        var id = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceGroupRepository>()
            .InsertAsync(new AttendanceGroup(id, null, name, name, WorkPattern.Weekly(Guid.NewGuid(), Array.Empty<DayOfWeek>()), Array.Empty<OvertimeRule>())));
        return id;
    }

    protected Task ScheduleAsync(Guid employeeId, Guid groupId, DayKind kind, params DateOnly[] dates) => WithUnitOfWorkAsync(()
        => GetRequiredService<IEmployeeDayScheduleRepository>().InsertManyAsync(dates.Select(d => new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, d,
            new ScheduleDecision(kind, groupId, null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern,
                DateTime.SpecifyKind(d.ToDateTime(default), DateTimeKind.Utc), DateTime.SpecifyKind(d.ToDateTime(default).AddDays(1), DateTimeKind.Utc)))).ToList()));

    protected async Task<Guid> PersonAsync(string no, Guid? employeeId, params (DateOnly Date, int Minute)[] cards)
    {
        var id = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var person = new OvertimeMachinePerson(id, null, no, "机器" + no);
            person.AssignEmployee(employeeId);
            await GetRequiredService<IOvertimeMachinePersonRepository>().InsertAsync(person);
            await GetRequiredService<IOvertimeMachinePunchRepository>()
                .InsertManyAsync(cards.Select(c => new OvertimeMachinePunch(Guid.NewGuid(), null, id, c.Date, c.Minute, Guid.NewGuid())).ToList());
        });
        return id;
    }

    protected Task RuleAsync(Guid groupId, TimeSpan start, DateOnly? from = null) => WithUnitOfWorkAsync(() =>
    {
        var rule = new OvertimeMachineRule(Guid.NewGuid(), null, groupId, from ?? From);
        rule.SetTimes(start, Cutoff);
        return GetRequiredService<IOvertimeMachineRuleRepository>().InsertAsync(rule);
    });

    protected static int At(int hour, int minute) => hour * 60 + minute;
    protected static DateOnly Nov(int day) => new(2026, 11, day);
    protected static GetOvertimeMachineListInput Query(Action<GetOvertimeMachineListInput>? set = null)
    {
        var input = new GetOvertimeMachineListInput { From = From, To = To };
        set?.Invoke(input);
        return input;
    }
}

public class OvertimeMachine_Tests : OvertimeMachineTestBase
{
    [Fact]
    public async Task Import_assign_and_list_end_to_end()
    {
        var group = await GroupAsync("六组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3));
        await ScheduleAsync(B, group, DayKind.ScheduledWorkday, Nov(3));
        await RuleAsync(group, Start);
        await GetRequiredService<IImportAppService>().ImportAsync(new ImportFileInput
        {
            Kind = ImportKind.OvertimeMachine,
            File = new RemoteStreamContent(OvertimeMachineImport_Tests.Workbook(
                new("1001", AttendanceTestData.EmployeeAName, (3, "18:30\n21:05")), new("1002", "机器名", (3, "20:00"))), "加班机.xlsx")
        });

        var row = (await Service.GetListAsync(Query())).Items.ShouldHaveSingleItem();
        (row.EmployeeId, row.TotalMinutes, row.WorkdayMinutes, row.RestDayMinutes, row.OvertimeDays).ShouldBe((A, 125, 125, 0, 1));
        (row.Name, row.WeComAccount, row.DepartmentName, row.AttendanceGroupName).ShouldBe(("张三", "zhangsan", "研发中心/平台组", "六组"));
        var unassigned = (await Service.GetUnassignedAsync()).Items.ShouldHaveSingleItem();
        (unassigned.MachineNo, unassigned.CardCount, unassigned.FirstDate, unassigned.LastDate).ShouldBe(("1002", 1, Nov(3), Nov(3)));

        await Service.AssignAsync(unassigned.Id, new AssignOvertimeMachinePersonDto { EmployeeId = B });

        (await Service.GetListAsync(Query())).Items.Select(r => (r.EmployeeId, r.TotalMinutes)).ShouldBe(new[] { (A, 125), (B, 60) });
        (await Service.GetUnassignedAsync()).Items.ShouldBeEmpty();
        (await Service.GetPersonsAsync()).Items.Select(p => (p.MachineNo, p.EmployeeName)).ShouldBe(new[] { ("1001", "张三"), ("1002", "李四") });

        var employee = await Service.GetEmployeeAsync(A, From, To);
        (employee.TotalMinutes, employee.HasRule).ShouldBe((125, true));
        var day = employee.Days.ShouldHaveSingleItem();
        day.Punches.ShouldBe(new[] { "2026-11-03T18:30", "2026-11-03T21:05" });
        (day.Date, day.IsWorkday, day.StartTime, day.EndTime, day.Minutes, day.Issue, day.AttendanceGroupName)
            .ShouldBe((Nov(3), true, "2026-11-03T19:00", "2026-11-03T21:05", 125, OvertimeMachineIssue.None, "六组"));
    }

    [Fact]
    public async Task Reassign_and_clear_take_effect()
    {
        var group = await GroupAsync("六组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3));
        await ScheduleAsync(B, group, DayKind.ScheduledWorkday, Nov(3));
        await RuleAsync(group, Start);
        var person = await PersonAsync("1001", A, (Nov(3), At(21, 5)));

        await Service.AssignAsync(person, new AssignOvertimeMachinePersonDto { EmployeeId = B });
        (await Service.GetListAsync(Query())).Items.Select(r => (r.EmployeeId, r.TotalMinutes)).ShouldBe(new[] { (B, 125) });

        await Should.ThrowAsync<EntityNotFoundException>(() => Service.AssignAsync(person, new AssignOvertimeMachinePersonDto { EmployeeId = Guid.NewGuid() }));

        await Service.AssignAsync(person, new AssignOvertimeMachinePersonDto());
        (await Service.GetListAsync(Query())).TotalCount.ShouldBe(0);
        (await Service.GetUnassignedAsync()).Items.ShouldHaveSingleItem().Id.ShouldBe(person);
    }

    [Fact]
    public async Task Persons_without_cards_are_not_waiting_for_assignment()
    {
        await PersonAsync("1001", null);

        (await Service.GetUnassignedAsync()).Items.ShouldBeEmpty();
        var person = (await Service.GetPersonsAsync()).Items.ShouldHaveSingleItem();
        (person.CardCount, person.FirstDate, person.LastDate).ShouldBe((0, null, null));
    }

    [Fact]
    public async Task Two_machine_persons_of_one_employee_count_once()
    {
        var group = await GroupAsync("六组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3));
        await ScheduleAsync(A, group, DayKind.RestDay, Nov(7));
        await RuleAsync(group, Start);
        await PersonAsync("1001", A, (Nov(3), At(21, 5)), (Nov(7), At(9, 0)));
        await PersonAsync("1002", A, (Nov(3), At(21, 5)), (Nov(7), At(17, 0)));

        var row = (await Service.GetListAsync(Query())).Items.ShouldHaveSingleItem();
        (row.WorkdayMinutes, row.RestDayMinutes, row.TotalMinutes, row.OvertimeDays).ShouldBe((125, 480, 605, 2));
    }

    [Fact]
    public async Task Card_before_cutoff_counts_in_previous_month()
    {
        var group = await GroupAsync("六组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(30), new DateOnly(2026, 12, 1));
        await RuleAsync(group, Start);
        await PersonAsync("1001", A, (new DateOnly(2026, 12, 1), At(0, 39)));

        (await Service.GetListAsync(Query(q => { q.From = new(2026, 12, 1); q.To = new(2026, 12, 31); }))).Items.ShouldBeEmpty();
        (await Service.GetListAsync(Query())).Items.ShouldHaveSingleItem().TotalMinutes.ShouldBe(339);
        var day = (await Service.GetEmployeeAsync(A, From, To)).Days.ShouldHaveSingleItem();
        (day.Date, day.EndTime).ShouldBe((Nov(30), "2026-12-01T00:39"));
    }

    [Fact]
    public async Task Rule_change_applies_without_reimport()
    {
        var group = await GroupAsync("七组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3), Nov(10), Nov(17));
        await PersonAsync("1001", A, (Nov(3), At(21, 5)), (Nov(10), At(21, 5)), (Nov(17), At(21, 5)));

        async Task<int[]> MinutesAsync() => (await Service.GetEmployeeAsync(A, From, To)).Days.Select(d => d.Minutes).ToArray();
        Task<OvertimeMachineRuleDto> SaveAsync(int day, TimeSpan? start) => Service.SaveRuleAsync(new SaveOvertimeMachineRuleDto
        { AttendanceGroupId = group, EffectiveFrom = Nov(day), StartTime = start, NightCutoff = start == null ? null : Cutoff, MinLastPunch = start + TimeSpan.FromMinutes(40),
            LunchStart = start == null ? null : TimeSpan.FromHours(12), LunchEnd = start == null ? null : TimeSpan.FromHours(13.5), Stopped = start == null });

        await SaveAsync(1, Start);
        (await MinutesAsync()).ShouldBe(new[] { 125, 125, 125 });
        await SaveAsync(1, new TimeSpan(18, 30, 0));
        (await MinutesAsync()).ShouldBe(new[] { 155, 155, 155 });

        // 每天取生效日不晚于当天的最近一条，停止统计的那条也算一条
        await SaveAsync(10, Start);
        var stopped = await SaveAsync(17, null);
        (await MinutesAsync()).ShouldBe(new[] { 155, 125, 0 });
        (await Service.GetRulesAsync()).Items.Select(r => (r.EffectiveFrom, r.StartTime, r.MinLastPunch, r.Stopped, r.AttendanceGroupName)).ShouldBe(new[]
        {
            (Nov(1), (TimeSpan?)new TimeSpan(18, 30, 0), (TimeSpan?)new TimeSpan(19, 10, 0), false, "七组"), (Nov(10), Start, new TimeSpan(19, 40, 0), false, "七组"), (Nov(17), null, null, true, "七组")
        });

        (await Service.GetRulesAsync()).Items.Select(r => (r.LunchStart, r.LunchEnd)).ShouldBe(new[]
        {
            ((TimeSpan?)TimeSpan.FromHours(12), (TimeSpan?)TimeSpan.FromHours(13.5)), (TimeSpan.FromHours(12), TimeSpan.FromHours(13.5)), (null, null)
        });

        await Service.DeleteRuleAsync(stopped.Id);
        (await MinutesAsync()).ShouldBe(new[] { 155, 125, 125 });
    }

    [Fact]
    public async Task Both_durations_are_given_per_day_person_and_filter()
    {
        var group = await GroupAsync("七组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3), Nov(4));
        await PersonAsync("1", A, (Nov(3), At(19, 30)), (Nov(4), At(21, 0)));
        await Service.SaveRuleAsync(new SaveOvertimeMachineRuleDto { AttendanceGroupId = group, EffectiveFrom = From, StartTime = Start, NightCutoff = Cutoff, MinLastPunch = new TimeSpan(19, 40, 0) });

        var list = await Service.GetListAsync(Query(q => q.Sorting = "thresholdTotalMinutes desc"));
        var row = list.Items.ShouldHaveSingleItem();
        (row.ThresholdTotalMinutes, row.TotalMinutes).ShouldBe((120, 150));
        (list.Totals.ThresholdTotalMinutes, list.Totals.TotalMinutes).ShouldBe((120, 150));
        (await Service.GetEmployeeAsync(A, From, To)).Days.Select(d => (d.ThresholdMinutes, d.Minutes)).ShouldBe(new[] { (0, 30), (120, 120) });
    }

    [Theory]
    [InlineData(2.0, null, 0)]
    [InlineData(2.01, null, 1)]
    [InlineData(null, 2.5, 0)]
    [InlineData(null, 2.51, 1)]
    [InlineData(2.5, 2.5, 0)]
    public async Task Filters_people_below_hours(double? valid1, double? valid2, int expected)
    {
        var group = await GroupAsync("七组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3), Nov(4));
        await PersonAsync("1", A, (Nov(3), At(19, 30)), (Nov(4), At(21, 0)));
        await Service.SaveRuleAsync(new SaveOvertimeMachineRuleDto { AttendanceGroupId = group, EffectiveFrom = From, StartTime = Start, NightCutoff = Cutoff, MinLastPunch = new TimeSpan(19, 40, 0) });

        var list = await Service.GetListAsync(Query(q => { q.Valid1HoursBelow = (decimal?)valid1; q.Valid2HoursBelow = (decimal?)valid2; }));
        (list.TotalCount, list.Totals.People).ShouldBe((expected, expected));
    }

    [Fact]
    public async Task List_tells_who_missed_the_target()
    {
        var group = await GroupAsync("七组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3), Nov(4));
        await PersonAsync("1", A, (Nov(3), At(19, 30)), (Nov(4), At(21, 0)));
        await Service.SaveRuleAsync(new SaveOvertimeMachineRuleDto { AttendanceGroupId = group, EffectiveFrom = From, StartTime = Start, NightCutoff = Cutoff, MinLastPunch = new TimeSpan(19, 40, 0) });

        var unset = await Service.GetListAsync(Query());
        (unset.Items.Single().TargetHours, unset.Totals.Valid1MissedPeople).ShouldBe(((decimal?)null, (int?)null));

        // 有效时长1 是 2 小时，有效时长2 是 2.5 小时
        await Service.SetTargetAsync(new OvertimeMachineTargetDto { Hours = 2.5m });
        var list = await Service.GetListAsync(Query());
        var row = list.Items.Single();
        (row.TargetHours, row.Valid1Reached, row.Valid2Reached).ShouldBe(((decimal?)2.5m, (bool?)false, (bool?)true));
        (list.Totals.Valid1MissedPeople, list.Totals.Valid2MissedPeople).ShouldBe(((int?)1, (int?)0));

        async Task<long> CountAsync(bool? reached1, bool? reached2)
            => (await Service.GetListAsync(Query(q => { q.Valid1Reached = reached1; q.Valid2Reached = reached2; }))).TotalCount;
        (await CountAsync(false, null), await CountAsync(true, null), await CountAsync(null, true), await CountAsync(false, false)).ShouldBe((1L, 0L, 1L, 0L));

        (await Service.GetListAsync(Query(q => q.From = new DateOnly(2026, 10, 31)))).Totals.Valid1MissedPeople.ShouldBeNull();
    }

    [Fact]
    public async Task Rule_needs_an_existing_group_and_either_times_or_stop()
    {
        var group = await GroupAsync("七组");
        SaveOvertimeMachineRuleDto Rule(Guid id, TimeSpan? start, TimeSpan? cutoff, bool stopped)
            => new() { AttendanceGroupId = id, EffectiveFrom = From, StartTime = start, NightCutoff = cutoff, Stopped = stopped };
        var stoppedWithThreshold = Rule(group, null, null, true);
        stoppedWithThreshold.MinLastPunch = new TimeSpan(19, 40, 0);

        await Should.ThrowAsync<EntityNotFoundException>(() => Service.SaveRuleAsync(Rule(Guid.NewGuid(), Start, Cutoff, false)));
        foreach (var rule in new[] { Rule(group, null, null, false), Rule(group, Start, null, false), Rule(group, null, Cutoff, false), Rule(group, Start, Cutoff, true), stoppedWithThreshold })
            (await Should.ThrowAsync<BusinessException>(() => Service.SaveRuleAsync(rule))).Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineRuleIncomplete);
        (await Service.GetRulesAsync()).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task No_rule_days_are_not_issues()
    {
        var group = await GroupAsync("零组");
        await ScheduleAsync(A, group, DayKind.ScheduledWorkday, Nov(3));
        await PersonAsync("1001", A, (Nov(3), At(21, 5)));
        // 没有排班的一天是异常
        await PersonAsync("1002", B, (Nov(3), At(21, 5)));

        var rows = (await Service.GetListAsync(Query())).Items.ToDictionary(r => r.EmployeeId);
        (rows[A].IssueDays, rows[A].NoRuleDays, rows[A].TotalMinutes).ShouldBe((0, 1, 0));
        (rows[B].IssueDays, rows[B].NoRuleDays).ShouldBe((1, 0));
        (await Service.GetListAsync(Query(q => q.HasIssue = true))).Items.Select(r => r.EmployeeId).ShouldBe(new[] { B });
        (await Service.GetListAsync(Query(q => q.HasIssue = false))).Items.Select(r => r.EmployeeId).ShouldBe(new[] { A });
        (await Service.GetEmployeeAsync(A, From, To)).HasRule.ShouldBeFalse();
    }

    [Fact]
    public async Task Issues_list_one_row_per_issue_day()
    {
        var (withRule, noRule) = (await GroupAsync("有规则"), await GroupAsync("无规则"));
        await ScheduleAsync(A, withRule, DayKind.ScheduledWorkday, Nov(3), Nov(4));
        await ScheduleAsync(A, noRule, DayKind.ScheduledWorkday, Nov(6));
        await ScheduleAsync(B, withRule, DayKind.RestDay, Nov(7));
        await RuleAsync(withRule, Start);
        // 3 号正常；4 号只有起算前的卡；6 号考勤组没有规则；B 的 3 号没有排班、7 号休息日只一张卡
        await PersonAsync("1001", A, (Nov(3), At(21, 5)), (Nov(4), At(18, 0)), (Nov(6), At(21, 0)));
        await PersonAsync("1002", B, (Nov(3), At(21, 0)), (Nov(7), At(9, 0)));

        async Task<(Guid, DateOnly, OvertimeMachineIssue)[]> RowsAsync(Action<GetOvertimeMachineIssuesInput>? set = null)
        {
            var input = new GetOvertimeMachineIssuesInput { From = From, To = To };
            set?.Invoke(input);
            return (await Service.GetIssuesAsync(input)).Items.Select(i => (i.EmployeeId, i.Date, i.Issue)).ToArray();
        }

        (await RowsAsync()).ShouldBe(new[]
        {
            (B, Nov(3), OvertimeMachineIssue.NoSchedule), (A, Nov(4), OvertimeMachineIssue.OnlyBeforeStart), (B, Nov(7), OvertimeMachineIssue.SinglePunchOnRestDay)
        });
        (await RowsAsync(q => q.Issue = OvertimeMachineIssue.NoRule)).ShouldBe(new[] { (A, Nov(6), OvertimeMachineIssue.NoRule) });
        (await RowsAsync(q => q.Issue = OvertimeMachineIssue.None)).ShouldBeEmpty();
        (await RowsAsync(q => q.Issue = OvertimeMachineIssue.NoSchedule)).Select(r => r.Item1).ShouldBe(new[] { B });
        // 按当天所在的组，不是人最后所在的组（A 最后在无规则组）
        (await RowsAsync(q => q.AttendanceGroupId = withRule)).Select(r => r.Item2).ShouldBe(new[] { Nov(4), Nov(7) });
        (await RowsAsync(q => q.Filter = "zhangs")).Select(r => r.Item2).ShouldBe(new[] { Nov(4) });
        (await RowsAsync(q => q.DepartmentId = AttendanceTestData.DepartmentChildId)).Select(r => r.Item1).ShouldBe(new[] { A });
        (await RowsAsync(q => q.Sorting = "name desc")).Select(r => r.Item1).ShouldBe(new[] { B, B, A });

        var page = await Service.GetIssuesAsync(new GetOvertimeMachineIssuesInput { From = From, To = To, MaxResultCount = 1, SkipCount = 1 });
        (page.TotalCount, page.Items.ShouldHaveSingleItem().Date).ShouldBe((3, Nov(4)));
        // 各原因天数不随原因筛选与分页变
        (await Service.GetIssuesAsync(new GetOvertimeMachineIssuesInput { From = From, To = To, Issue = OvertimeMachineIssue.NoRule, MaxResultCount = 1 }))
            .Counts.Select(c => (c.Issue, c.Days)).ShouldBe(new[]
            {
                (OvertimeMachineIssue.NoSchedule, 1), (OvertimeMachineIssue.NoRule, 1), (OvertimeMachineIssue.SinglePunchOnRestDay, 1), (OvertimeMachineIssue.OnlyBeforeStart, 1)
            });
        (await Service.GetListAsync(Query(q => q.MaxResultCount = 1))).Totals.IssueDays.ShouldBe(3);
    }

    [Fact]
    public async Task Totals_cover_all_filtered_rows()
    {
        await SeedTwoAsync();

        var first = await Service.GetListAsync(Query(q => q.MaxResultCount = 1));
        first.Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(A);
        first.TotalCount.ShouldBe(2);
        (first.Totals.People, first.Totals.WorkdayMinutes, first.Totals.RestDayMinutes, first.Totals.TotalMinutes).ShouldBe((2, 125, 100, 225));
        (await Service.GetListAsync(Query(q => { q.MaxResultCount = 1; q.SkipCount = 1; }))).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(B);
        (await Service.GetListAsync(Query(q => { q.MaxResultCount = 1; q.Sorting = "totalMinutes asc"; }))).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(B);
        // 不认识的排序列退回默认
        (await Service.GetListAsync(Query(q => q.Sorting = "Name.Length desc"))).Items[0].EmployeeId.ShouldBe(A);
    }

    [Fact]
    public async Task Filters_narrow_rows_and_totals()
    {
        var (groupA, _) = await SeedTwoAsync();

        async Task<Guid[]> IdsAsync(Action<GetOvertimeMachineListInput> set)
        {
            var list = await Service.GetListAsync(Query(set));
            list.Totals.People.ShouldBe(list.Items.Count);
            return list.Items.Select(r => r.EmployeeId).ToArray();
        }
        (await IdsAsync(q => q.AttendanceGroupId = groupA)).ShouldBe(new[] { A });
        (await IdsAsync(q => q.Filter = "李")).ShouldBe(new[] { B });
        (await IdsAsync(q => q.Filter = "ZHANGS")).ShouldBe(new[] { A });
        (await IdsAsync(q => q.DepartmentId = AttendanceTestData.DepartmentChildId)).ShouldBe(new[] { A });
        (await IdsAsync(q => q.DepartmentId = AttendanceTestData.DepartmentRootId)).ShouldBe(new[] { A, B });
    }

    [Theory]
    [InlineData("2026-11-02", "2026-11-01", false)]
    [InlineData("2025-11-01", "2026-11-01", true)]
    [InlineData("2025-11-01", "2026-11-02", false)]
    [InlineData("0001-01-01", "0001-01-01", false)]
    [InlineData("9999-12-31", "9999-12-31", false)]
    public async Task Range_is_limited(string from, string to, bool ok)
    {
        var query = Query(q => { q.From = DateOnly.Parse(from); q.To = DateOnly.Parse(to); });
        if (ok)
        {
            (await Service.GetListAsync(query)).TotalCount.ShouldBe(0);
            return;
        }
        (await Should.ThrowAsync<BusinessException>(() => Service.GetListAsync(query))).Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineRangeInvalid);
        (await Should.ThrowAsync<BusinessException>(() => Service.GetEmployeeAsync(A, query.From, query.To))).Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineRangeInvalid);
    }

    [Fact]
    public async Task Export_prorates_the_target_of_people_employed_part_of_the_month()
    {
        var groupId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            // 周日休，11 月有 25 个工作日
            await GetRequiredService<IAttendanceGroupRepository>()
                .InsertAsync(new AttendanceGroup(groupId, null, "大组", "大组", WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Sunday }), Array.Empty<OvertimeRule>()));
            foreach (var id in new[] { A, B })
                await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, id, groupId, From, null, AssignmentSource.Manual, null, null));
            var employees = GetRequiredService<IEmployeeRepository>();
            await employees.UpdateAsync((await employees.GetAsync(A)).CorrectHireDate(Nov(16)));
        });
        // A 入职后 13 个工作日，入职前没有排班行
        await ScheduleAsync(A, groupId, DayKind.ScheduledWorkday, Enumerable.Range(16, 15).Select(Nov).Where(d => d.DayOfWeek != DayOfWeek.Sunday).ToArray());
        await ScheduleAsync(A, groupId, DayKind.RestDay, Nov(22), Nov(29));
        await ScheduleAsync(B, groupId, DayKind.ScheduledWorkday, Nov(17));
        await RuleAsync(groupId, Start);
        await PersonAsync("1001", A, (Nov(17), At(21, 5)));
        await PersonAsync("1002", B, (Nov(17), At(20, 0)));
        async Task<Dictionary<string, object?>> TargetsAsync(DateOnly from)
        {
            // 导出不分页，也不随分页参数变
            var file = await Service.ExportAsync(Query(q => { q.From = from; q.MaxResultCount = 1; }));
            var stream = new MemoryStream();
            await file.GetStream().CopyToAsync(stream);
            MiniExcel.GetSheetNames(stream).ShouldBe(new[] { "原始数据", "分析", "说明" });
            return MiniExcel.Query(stream, false, "分析", startCell: "A4").Cast<IDictionary<string, object?>>()
                .Where(r => r["D"] != null).ToDictionary(r => (string)r["D"]!, r => r["J"]);
        }

        (await TargetsAsync(From)).Values.ShouldAllBe(v => v == null);

        await Service.SetTargetAsync(new OvertimeMachineTargetDto { Hours = 16m });

        (await Service.ExportAsync(Query())).FileName.ShouldBe("弹性时长统计2026.11.1-11.30.xlsx");
        var targets = await TargetsAsync(From);
        Convert.ToDouble(targets["张三"]).ShouldBe(16d * 13 / 25, 1e-9);
        Convert.ToDouble(targets["李四"]).ShouldBe(16d);
        (await TargetsAsync(new DateOnly(2026, 10, 31))).Values.ShouldAllBe(v => v == null);
    }

    [Fact]
    public async Task Monthly_target_is_blank_until_set_and_must_be_positive()
    {
        (await Service.GetTargetAsync()).Hours.ShouldBeNull();
        foreach (var hours in new[] { 0m, -1m })
            (await Should.ThrowAsync<BusinessException>(() => Service.SetTargetAsync(new OvertimeMachineTargetDto { Hours = hours }))).Code.ShouldBe(AttendanceErrorCodes.OvertimeMachineTargetInvalid);
        await Service.SetTargetAsync(new OvertimeMachineTargetDto { Hours = 16.5m });
        (await Service.GetTargetAsync()).Hours.ShouldBe(16.5m);
        await Service.SetTargetAsync(new OvertimeMachineTargetDto());
        (await Service.GetTargetAsync()).Hours.ShouldBeNull();
    }

    [Theory]
    [InlineData("totalMinutes desc,name", "BA")]
    [InlineData("name,totalMinutes desc", "AB")]
    [InlineData("overtimeDays,totalMinutes", "AB")]
    [InlineData("overtimeDays, totalMinutes desc", "BA")]
    [InlineData("bogus desc,name", "AB")]
    [InlineData("bogus,other desc", "BA")]
    public async Task Sorting_chains_known_columns_in_order(string sorting, string expected)
    {
        // A 125 分钟、B 180 分钟，加班天数都是 1
        await SeedTwoAsync();
        await PersonAsync("1003", B, (Nov(7), At(12, 0)));

        string.Concat((await Service.GetListAsync(Query(q => q.Sorting = sorting))).Items.Select(r => r.EmployeeId == A ? "A" : "B")).ShouldBe(expected);
    }

    /// <summary>A 工作日 125 分钟，B 休息日 100 分钟，各在一个组。</summary>
    private async Task<(Guid GroupA, Guid GroupB)> SeedTwoAsync()
    {
        var (a, b) = (await GroupAsync("六组"), await GroupAsync("七组"));
        await ScheduleAsync(A, a, DayKind.ScheduledWorkday, Nov(3));
        await ScheduleAsync(B, b, DayKind.RestDay, Nov(7));
        await RuleAsync(a, Start);
        await RuleAsync(b, Start);
        await PersonAsync("1001", A, (Nov(3), At(21, 5)));
        await PersonAsync("1002", B, (Nov(7), At(9, 0)), (Nov(7), At(10, 40)));
        return (a, b);
    }
}

public class OvertimeMachine_Trend_Tests : OvertimeMachineTestBase
{
    /// <summary>今天是 11 月 15 日（周日），已过的工作日算到 14 号。</summary>
    protected override void AfterAddApplication(IServiceCollection services)
    {
        base.AfterAddApplication(services);
        services.Replace(ServiceDescriptor.Singleton<IClock>(new FixedTestClock(new DateTime(2026, 11, 15, 2, 0, 0, DateTimeKind.Utc))));
    }

    [Fact]
    public async Task List_projects_who_will_miss_this_month()
    {
        var c = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().InsertAsync(new Employee(c, null, "王五")));
        var group = await GroupAsync("六组");
        // 周日休：11 月 25 个工作日，到 14 号已过 12 个
        var days = Enumerable.Range(1, 30).Select(Nov).ToList();
        foreach (var id in new[] { A, B, c })
        {
            await ScheduleAsync(id, group, DayKind.ScheduledWorkday, days.Where(d => d.DayOfWeek != DayOfWeek.Sunday).ToArray());
            await ScheduleAsync(id, group, DayKind.RestDay, days.Where(d => d.DayOfWeek == DayOfWeek.Sunday).ToArray());
        }
        await RuleAsync(group, Start);
        // A 480 分推到 1000；B 120 分推到 250，15 号当天的 540 分不算；C 已达标
        await PersonAsync("1001", A, (Nov(3), At(23, 0)), (Nov(4), At(23, 0)));
        await PersonAsync("1002", B, (Nov(3), At(21, 0)), (Nov(15), At(9, 0)), (Nov(15), At(18, 0)));
        await PersonAsync("1003", c, (Nov(3), At(23, 0)), (Nov(4), At(23, 0)), (Nov(5), At(23, 0)), (Nov(6), At(23, 0)));
        await Service.SetTargetAsync(new OvertimeMachineTargetDto { Hours = 16m });

        var list = await Service.GetListAsync(Query());
        var rows = list.Items.ToDictionary(r => r.EmployeeId);
        (rows[A].ProjectedMinutes, rows[A].TrendReached).ShouldBe(((int?)1000, (bool?)true));
        (rows[B].TotalMinutes, rows[B].ProjectedMinutes, rows[B].TrendReached).ShouldBe((660, (int?)250, (bool?)false));
        (rows[c].Valid2Reached, rows[c].ProjectedMinutes, rows[c].TrendReached).ShouldBe(((bool?)true, (int?)null, (bool?)null));
        (list.Totals.TrendMissedPeople, list.Totals.ProjectionAsOf).ShouldBe(((int?)1, (DateOnly?)Nov(14)));
        (await Service.GetListAsync(Query(q => q.TrendReached = false))).Items.Select(r => r.EmployeeId).ShouldBe(new[] { B });
        (await Service.GetListAsync(Query(q => q.Sorting = "projectedMinutes"))).Items.Select(r => r.EmployeeId).ShouldBe(new[] { c, B, A });

        // 不从当月 1 日开始，或跨月，都不推算
        foreach (var from in new[] { Nov(2), new DateOnly(2026, 10, 31) })
        {
            var outside = await Service.GetListAsync(Query(q => q.From = from));
            outside.Items.ShouldAllBe(r => r.TrendReached == null);
            (outside.Totals.TrendMissedPeople, outside.Totals.ProjectionAsOf).ShouldBe((null, null));
        }
    }

    /// <summary>周日休：11 月 25 个工作日，到 9 号已过 7 个。</summary>
    private async Task SixDayWeekAsync()
    {
        var group = await GroupAsync("六组");
        var days = Enumerable.Range(1, 30).Select(Nov).ToList();
        foreach (var id in new[] { A, B })
        {
            await ScheduleAsync(id, group, DayKind.ScheduledWorkday, days.Where(d => d.DayOfWeek != DayOfWeek.Sunday).ToArray());
            await ScheduleAsync(id, group, DayKind.RestDay, days.Where(d => d.DayOfWeek == DayOfWeek.Sunday).ToArray());
        }
        await RuleAsync(group, Start);
        await Service.SetTargetAsync(new OvertimeMachineTargetDto { Hours = 16m });
    }

    [Fact]
    public async Task Projection_stops_at_the_latest_imported_card()
    {
        await SixDayWeekAsync();
        // 卡只导到 9 号：A 480 分按 7 个工作日推到 1714；B 最近没有卡，照样按 9 号截，120 分推到 429
        await PersonAsync("1001", A, (Nov(3), At(23, 0)), (Nov(9), At(23, 0)));
        await PersonAsync("1002", B, (Nov(3), At(21, 0)));

        var list = await Service.GetListAsync(Query());
        var rows = list.Items.ToDictionary(r => r.EmployeeId);
        (rows[A].ProjectedMinutes, rows[A].TrendReached).ShouldBe(((int?)1714, (bool?)true));
        (rows[B].ProjectedMinutes, rows[B].TrendReached).ShouldBe(((int?)429, (bool?)false));
        (list.Totals.TrendMissedPeople, list.Totals.ProjectionAsOf).ShouldBe(((int?)1, (DateOnly?)Nov(9)));
    }

    [Fact]
    public async Task No_projection_when_nobody_below_target_has_an_elapsed_workday()
    {
        await SixDayWeekAsync();
        // 卡只到 1 号（周日），截止日前没有工作日，谁都推算不出来
        await PersonAsync("1001", A, (Nov(1), At(23, 0)));

        var list = await Service.GetListAsync(Query());
        list.Items.Single().Valid2Reached.ShouldBe(false);
        list.Items.Single().ProjectedMinutes.ShouldBeNull();
        (list.Totals.TrendMissedPeople, list.Totals.ProjectionAsOf).ShouldBe((null, null));
    }
}

public class AuthenticatedPrincipalAccessor : ThreadCurrentPrincipalAccessor
{
    protected override ClaimsPrincipal GetClaimsPrincipal()
        => new(new ClaimsIdentity(new[] { new Claim(AbpClaimTypes.UserId, AttendanceTestData.CurrentUserId.ToString()) }, "Test"));
}

public abstract class OvertimeMachineGrantedTestBase : OvertimeMachineTestBase
{
    protected abstract IReadOnlySet<string> Granted { get; }

    protected override void AfterAddApplication(IServiceCollection services)
    {
        base.AfterAddApplication(services);
        var granted = Granted;
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => granted.Contains(ci.Arg<string>()));
        checker.IsGrantedAsync(Arg.Any<ClaimsPrincipal?>(), Arg.Any<string>()).Returns(ci => granted.Contains(ci.ArgAt<string>(1)));
        services.Replace(ServiceDescriptor.Singleton(checker));
        // 类级 [Authorize] 要求已登录；底座的假身份没有认证类型
        services.Replace(ServiceDescriptor.Singleton<ICurrentPrincipalAccessor, AuthenticatedPrincipalAccessor>());
        // 测试底座默认放行一切授权；这里换回真实的授权链，[Authorize] 才会真正检查权限
        services.Replace(ServiceDescriptor.Transient<IMethodInvocationAuthorizationService, MethodInvocationAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAbpAuthorizationService, AbpAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAuthorizationService, AbpAuthorizationService>());
    }
}

public class OvertimeMachine_ReadOnly_Tests : OvertimeMachineGrantedTestBase
{
    protected override IReadOnlySet<string> Granted { get; } = new HashSet<string> { AttendancePermissions.FlexibleHours.Default };

    [Fact]
    public async Task Flexible_hours_viewer_reads_stats_only()
    {
        var group = await GroupAsync("六组");
        var person = await PersonAsync("1001", A, (Nov(3), At(21, 5)));

        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.AssignAsync(person, new AssignOvertimeMachinePersonDto()));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.SaveRuleAsync(
            new SaveOvertimeMachineRuleDto { AttendanceGroupId = group, EffectiveFrom = From, StartTime = Start, NightCutoff = Cutoff }));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.DeleteRuleAsync(Guid.NewGuid()));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.SetTargetAsync(new OvertimeMachineTargetDto { Hours = 16m }));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.ExportAsync(Query()));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetIssuesAsync(new GetOvertimeMachineIssuesInput { From = From, To = To }));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetPersonsAsync());
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetUnassignedAsync());

        (await Service.GetListAsync(Query())).TotalCount.ShouldBe(1);
        (await Service.GetEmployeeAsync(A, From, To)).Days.ShouldNotBeEmpty();
        (await Service.GetRulesAsync()).Items.ShouldBeEmpty();
        (await Service.GetTargetAsync()).Hours.ShouldBeNull();
        var options = await Service.GetOptionsAsync();
        options.AttendanceGroups.ShouldContain(o => o.Name == "六组");
        var rowDepartment = (await Service.GetListAsync(Query())).Items.Single().DepartmentName;
        options.Departments.Single(o => o.Id == AttendanceTestData.DepartmentChildId).Name.ShouldBe(rowDepartment);
    }
}

public class OvertimeMachine_ReadOnlyExport_Tests : OvertimeMachineGrantedTestBase
{
    protected override IReadOnlySet<string> Granted { get; } = new HashSet<string>
        { AttendancePermissions.FlexibleHours.Default, AttendancePermissions.FlexibleHours.Export };

    [Fact]
    public async Task Flexible_hours_exporter_exports_without_hr_details()
    {
        await PersonAsync("1001", A, (Nov(3), At(21, 5)));

        (await Service.ExportAsync(Query())).GetStream().Length.ShouldBeGreaterThan(0);
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetIssuesAsync(new GetOvertimeMachineIssuesInput { From = From, To = To }));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetPersonsAsync());
    }
}

public abstract class OvertimeMachineHrGrantTestBase : OvertimeMachineGrantedTestBase
{
    protected abstract string Permission { get; }
    protected override IReadOnlySet<string> Granted => new HashSet<string> { Permission };

    protected async Task AssertHrOnlyAsync()
    {
        await PersonAsync("1001", A, (Nov(3), At(21, 5)));
        (await Service.GetPersonsAsync()).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(A);
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetListAsync(Query()));
    }
}

public class OvertimeMachine_PeriodsHolder_Tests : OvertimeMachineHrGrantTestBase
{
    protected override string Permission => AttendancePermissions.Periods.Default;

    [Fact]
    public Task Periods_holder_manages_persons_but_not_flexible_hours() => AssertHrOnlyAsync();
}

public class OvertimeMachine_ImportsHolder_Tests : OvertimeMachineHrGrantTestBase
{
    protected override string Permission => AttendancePermissions.Imports.Default;

    [Fact]
    public Task Imports_holder_manages_persons_but_not_flexible_hours() => AssertHrOnlyAsync();
}
