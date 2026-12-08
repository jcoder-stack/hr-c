using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Sync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Xunit;

namespace JcStack.Attendance.Settlement;

public abstract class WeComNoRecordAppServiceTestBase : WeComNoRecordTestBase
{
    protected const string Code = "2025-12";
    protected static readonly DateOnly Sat = new(2025, 12, 6);

    protected IWeComNoRecordAppService Service => GetRequiredService<IWeComNoRecordAppService>();

    protected Task PeriodAsync(bool closed = false) => WithUnitOfWorkAsync(() =>
    {
        var period = new AttendancePeriod(Guid.NewGuid(), null, Code, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31));
        if (closed) period.Close(null, DateTime.UtcNow, 480);
        return GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period);
    });

    /// <summary>租户时区是东八区，参数是当地时刻。</summary>
    protected static DateTime Utc(DateOnly date, int hour, int minute) => DateTime.SpecifyKind(date.ToDateTime(new TimeOnly(hour, minute)), DateTimeKind.Utc).AddHours(-8);

    protected Task UnwrittenAsync(Guid employeeId, DateOnly date, params DateTime[] timesUtc) => WithUnitOfWorkAsync(()
        => GetRequiredService<IWeComUnwrittenPunchRepository>().InsertManyAsync(
            timesUtc.Select(t => new WeComUnwrittenPunch(Guid.NewGuid(), null, employeeId, date, t, Guid.NewGuid())).ToList()));

    protected Task<PunchRecord> PunchAsync(Guid employeeId, DateTime utc) => WithUnitOfWorkAsync(()
        => GetRequiredService<IPunchRecordRepository>().InsertAsync(
            new PunchRecord(Guid.NewGuid(), null, employeeId, utc, PunchSource.WeCom, PunchKind.Normal, Guid.NewGuid().ToString("N"), null, null)));

    protected Task ScheduleAsync(Guid employeeId, params (DateOnly Date, DayKind Kind)[] days) => WithUnitOfWorkAsync(()
        => GetRequiredService<IEmployeeDayScheduleRepository>().InsertManyAsync(days.Select(d => new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, d.Date,
            new ScheduleDecision(d.Kind, Guid.NewGuid(), null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, Utc(d.Date, 0, 0), Utc(d.Date, 23, 59)))).ToList()));

    protected Task<EmployeePeriodViewDto> CalendarAsync(Guid employeeId) => GetRequiredService<IPeriodSummaryAppService>().GetEmployeeAsync(Code, employeeId);

    /// <summary>B 周一、周二缺日报，周一有两张未写入的卡（其一跨零点），周六休息日有一张。</summary>
    protected async Task SeedCalendarAsync(bool closed = false)
    {
        await SeedAsync();
        await PeriodAsync(closed);
        await ObserveAsync(B, Mon.AddDays(-1), "旧规则", 7);
        await ScheduleAsync(B, (Mon, DayKind.ScheduledWorkday), (Tue, DayKind.ScheduledWorkday), (Wed, DayKind.ScheduledWorkday), (Sat, DayKind.RestDay));
        await UnwrittenAsync(B, Mon, Utc(Mon, 20, 5), Utc(Tue, 1, 0));
        await UnwrittenAsync(B, Sat, Utc(Sat, 9, 0));
    }
}

public class WeComNoRecordAppService_Tests : WeComNoRecordAppServiceTestBase
{
    [Fact]
    public async Task Groups_people_by_group_rule_and_dates()
    {
        await SeedAsync();
        await PeriodAsync();
        var first = await PersonAsync("甲", "wecom-1");
        var second = await PersonAsync("乙", "wecom-2");
        var later = await PersonAsync("丙", "wecom-3");
        var group = await SeedGroupAsync(first, Mon);
        foreach (var id in new[] { first, second, later })
        {
            await ObserveAsync(id, Mon.AddDays(-1), "旧规则", 7);
            await DayAsync(id, Tue, 480, 0, group);
            await DayAsync(id, Wed, 0, 2, group);
            if (id == later) await DayAsync(id, Mon, 0, 2, group);
            else await DayAsync(id, Mon, 480, 0, group);
        }
        // 周六不在列出的日子里
        await UnwrittenAsync(first, Mon, Utc(Mon, 20, 5), Utc(Tue, 1, 0));
        await UnwrittenAsync(first, Sat, Utc(Sat, 9, 0));

        var groups = (await Service.GetListAsync(Code)).Items;

        groups.Count.ShouldBe(3);
        var shared = groups.Single(g => g.People.Count == 2);
        shared.AttendanceGroupId.ShouldBe(group);
        shared.AttendanceGroupName.ShouldBe("G");
        (shared.PreviousRuleName, shared.PreviousRuleId, shared.From, shared.To, shared.Ongoing).ShouldBe(("旧规则", 7L, Mon, Tue, false));
        shared.People.Select(p => p.EmployeeId).ShouldBe(new[] { first, second }, ignoreOrder: true);
        var person = shared.People.Single(p => p.EmployeeId == first);
        person.WeComAccount.ShouldBe("wecom-1");
        person.Dates.ShouldBe(new[] { Mon, Tue });
        person.UnwrittenPunches.Select(p => (p.Date, p.TimeLocal)).ShouldBe(new[]
        {
            (Mon, new DateTime(2025, 12, 1, 20, 5, 0)), (Mon, new DateTime(2025, 12, 2, 1, 0, 0))
        });
        shared.People.Single(p => p.EmployeeId == second).UnwrittenPunches.ShouldBeEmpty();

        groups.Single(g => g.People.Any(p => p.EmployeeId == later)).From.ShouldBe(Tue);
        groups.Single(g => g.People.Any(p => p.EmployeeId == B)).PreviousRuleName.ShouldBeNull();
    }

    [Fact]
    public async Task Confirmed_state_lists_confirmed_days_only()
    {
        await SeedAsync();
        await PeriodAsync();
        await CorrectAsync(Mon, new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480));

        (await Service.GetListAsync(Code, WeComNoRecordState.Confirmed)).Items.ShouldHaveSingleItem().People.ShouldHaveSingleItem().Dates.ShouldBe(new[] { Mon });
        (await Service.GetListAsync(Code)).Items.ShouldHaveSingleItem().People.ShouldHaveSingleItem().Dates.ShouldBe(new[] { Tue });
        var summary = await Service.GetSummaryAsync(Code);
        (summary.People, summary.Days).ShouldBe((1, 1));
    }

    [Fact]
    public async Task Punches_already_in_the_system_are_not_shown_as_unwritten()
    {
        await SeedCalendarAsync();
        // 到秒的卡与未写入卡同一分钟；另一张虽被作废，也是系统里有的
        await PunchAsync(B, Utc(Mon, 20, 5).AddSeconds(30));
        var voided = await PunchAsync(B, Utc(Tue, 1, 0));
        await CorrectAsync(Tue, new VoidPunchPayload(voided.Id, voided.ExternalRecordId, voided.PunchTimeUtc));

        var people = (await Service.GetListAsync(Code)).Items.SelectMany(g => g.People).ToList();
        people.ShouldNotBeEmpty();
        people.ShouldAllBe(p => p.UnwrittenPunches.Count == 0);
        var days = (await CalendarAsync(B)).Days;
        days.Single(d => d.Date == Mon).UnwrittenPunchTimesLocal.ShouldBeEmpty();
        days.Single(d => d.Date == Sat).UnwrittenPunchTimesLocal.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Employee_calendar_marks_the_day_and_shows_unwritten_punches()
    {
        await SeedCalendarAsync();
        await CorrectAsync(Tue, new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480));

        var days = (await CalendarAsync(B)).Days.ToDictionary(d => d.Date);

        var mark = days[Mon].WeComNoRecord.ShouldNotBeNull();
        (mark.From, mark.To, mark.Ongoing, mark.PreviousRuleName, mark.PreviousRuleId).ShouldBe((Mon, Mon, false, "旧规则", 7L));
        days[Mon].UnwrittenPunchTimesLocal.ShouldBe(new[] { new DateTime(2025, 12, 1, 20, 5, 0), new DateTime(2025, 12, 2, 1, 0, 0) });
        days[Tue].WeComNoRecord.ShouldBeNull();
        days[Sat].WeComNoRecord.ShouldBeNull();
        days[Sat].UnwrittenPunchTimesLocal.ShouldBe(new[] { new DateTime(2025, 12, 6, 9, 0, 0) });
    }

    [Fact]
    public async Task Closed_period_shows_nothing()
    {
        await SeedCalendarAsync(closed: true);

        (await Service.GetListAsync(Code)).Items.ShouldBeEmpty();
        (await Service.GetSummaryAsync(Code)).People.ShouldBe(0);
        (await CalendarAsync(B)).Days.ShouldAllBe(d => d.WeComNoRecord == null && d.UnwrittenPunchTimesLocal.Count == 0);
    }

    [Fact]
    public async Task Close_readiness_counts_but_does_not_block()
    {
        await SeedAsync();
        await PeriodAsync();
        var periods = GetRequiredService<IPeriodAppService>();

        var pending = await periods.GetCloseReadinessAsync(Code);
        (pending.WeComNoRecordEmployees, pending.WeComNoRecordDays).ShouldBe((1, 2));
        pending.CanClose.ShouldBeTrue();

        foreach (var date in new[] { Mon, Tue }) await CorrectAsync(date, new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480));
        var confirmed = await periods.GetCloseReadinessAsync(Code);
        (confirmed.WeComNoRecordEmployees, confirmed.WeComNoRecordDays, confirmed.CanClose).ShouldBe((0, 0, true));
    }

    [Fact]
    public async Task By_employee_list_carries_no_record_days()
    {
        await SeedAsync();
        var input = new GetEmployeeIssueListInput { From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 31), IncludeWeComNoRecord = true };
        async Task<int> DaysAsync() => (await GetRequiredService<IIssueAppService>().GetByEmployeeAsync(input)).Items.Single(i => i.EmployeeId == B).WeComNoRecordDays;

        (await DaysAsync()).ShouldBe(0);   // 还没有周期
        await PeriodAsync();
        (await DaysAsync()).ShouldBe(2);
        input.IncludeWeComNoRecord = false;
        (await DaysAsync()).ShouldBe(0);
    }
}

public class WeComNoRecordAppService_WithoutCalculationPermission_Tests : WeComNoRecordAppServiceTestBase
{
    protected override void AfterAddApplication(IServiceCollection services)
    {
        base.AfterAddApplication(services);
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() != AttendancePermissions.Calculation.Default);
        checker.IsGrantedAsync(Arg.Any<ClaimsPrincipal?>(), Arg.Any<string>()).Returns(ci => ci.ArgAt<string>(1) != AttendancePermissions.Calculation.Default);
        services.Replace(ServiceDescriptor.Singleton(checker));
        // 测试底座默认放行一切授权；这里换回真实的授权链，[Authorize] 才会真正检查权限
        services.Replace(ServiceDescriptor.Transient<IMethodInvocationAuthorizationService, MethodInvocationAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAbpAuthorizationService, AbpAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAuthorizationService, AbpAuthorizationService>());
    }

    [Fact]
    public async Task Requires_calculation_permission()
    {
        await PeriodAsync();

        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetSummaryAsync(Code));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetListAsync(Code));
    }

    [Fact]
    public async Task Calendar_and_close_readiness_do_not_need_it()
    {
        await SeedCalendarAsync();

        var day = (await CalendarAsync(B)).Days.Single(d => d.Date == Mon);
        day.WeComNoRecord.ShouldNotBeNull();
        day.UnwrittenPunchTimesLocal.Count.ShouldBe(2);
        (await GetRequiredService<IPeriodAppService>().GetCloseReadinessAsync(Code)).WeComNoRecordEmployees.ShouldBe(1);
    }
}
