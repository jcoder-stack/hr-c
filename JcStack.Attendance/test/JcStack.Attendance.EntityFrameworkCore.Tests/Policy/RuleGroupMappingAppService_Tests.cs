using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Policy;

public class RuleGroupMappingAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static DateOnly Nov(int day) => new(2026, 11, day);

    private Task<AttendanceGroup> InsertGroupAsync(string code, string name, bool active = true) => WithUnitOfWorkAsync(async () =>
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, code, name, WorkPattern.Weekly(Guid.NewGuid(), Array.Empty<DayOfWeek>()), Array.Empty<OvertimeRule>());
        group.SetActive(active);
        return await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group);
    });

    private async Task<Guid> CreateSalesGroupAsync()
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "SALES-ST", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(9), End = TimeSpan.FromHours(18) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13)
        });
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "SALES", Name = "销售组",
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } }
        });
        return group.Id;
    }

    [Fact]
    public async Task Register_mapping_regenerates_and_recalculates()
    {
        var sales = await CreateSalesGroupAsync();
        var employeeId = await WithUnitOfWorkAsync(async () =>
        {
            var employee = await GetRequiredService<IEmployeeRepository>().InsertAsync(new Employee(Guid.NewGuid(), null, "A004"));
            await GetRequiredService<IEmployeeRuleSpanRepository>().InsertAsync(new EmployeeRuleSpan(Guid.NewGuid(), null, employee.Id, "考勤组10（销售考勤）", Nov(3), Nov(5)));
            return employee.Id;
        });
        var service = GetRequiredService<IRuleGroupMappingAppService>();
        var assignments = GetRequiredService<IEmployeeAssignmentRepository>();

        // 11/3 起企微出现新规则、对应表里没有：不生成企微规则分配，待办列出
        await WithUnitOfWorkAsync(() => GetRequiredService<WeComRuleAssignmentWriter>().RegenerateAsync(new[] { employeeId }, Nov(1)));
        (await WithUnitOfWorkAsync(() => assignments.GetListByEmployeeAsync(employeeId))).ShouldNotContain(a => a.Source == AssignmentSource.WeComRule);
        var pending = (await service.GetUnregisteredAsync(Nov(1), Nov(30))).Items.ShouldHaveSingleItem();
        (pending.RuleName, pending.Key, pending.EmployeeCount, pending.FirstDate).ShouldBe(("考勤组10（销售考勤）", "考勤组10", 1, Nov(3)));

        // 停用组排不出班，不能作为对应目标
        var inactive = await InsertGroupAsync("OLD", "旧销售组", active: false);
        (await Should.ThrowAsync<BusinessException>(() => service.CreateAsync(new CreateRuleGroupMappingDto { Name = "考勤组10", AttendanceGroupId = inactive.Id, EffectiveFrom = Nov(3) })))
            .Code.ShouldBe(AttendanceErrorCodes.AttendanceGroupInactive);

        // HR 登记「考勤组10 → 销售组，11-03 起」
        var saved = await service.CreateAsync(new CreateRuleGroupMappingDto { Name = "考勤组10", AttendanceGroupId = sales, EffectiveFrom = Nov(3) });

        saved.AttendanceGroupName.ShouldBe("销售组");
        saved.RecalculationSkipped.ShouldBeEmpty();
        var generated = (await WithUnitOfWorkAsync(() => assignments.GetListByEmployeeAsync(employeeId))).Where(a => a.Source == AssignmentSource.WeComRule).ShouldHaveSingleItem();
        (generated.AttendanceGroupId, generated.EffectiveDate, generated.ExpiryDate).ShouldBe((sales, Nov(3), (DateOnly?)null));
        var runs = await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetPagedListAsync(0, 10));
        runs.ShouldContain(r => r.DateFrom == Nov(3) && r.DateTo == Nov(5) && r.EmployeeIds.Contains(employeeId));
        (await service.GetUnregisteredAsync(Nov(1), Nov(30))).Items.ShouldBeEmpty();
        (await service.GetListAsync()).Items.ShouldContain(m => m.Id == saved.Id && m.Key == "考勤组10" && m.AttendanceGroupId == sales);
    }

    [Fact]
    public async Task Regenerate_all_creates_assignments_for_everyone_once()
    {
        var sales = await CreateSalesGroupAsync();
        var office = await InsertGroupAsync("OFFICE", "办公组");
        var (first, second, closedRow) = await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var spans = GetRequiredService<IEmployeeRuleSpanRepository>();
            var a = await employees.InsertAsync(new Employee(Guid.NewGuid(), null, "A101"));
            var b = await employees.InsertAsync(new Employee(Guid.NewGuid(), null, "A102"));
            await spans.InsertAsync(new EmployeeRuleSpan(Guid.NewGuid(), null, a.Id, "考勤组10（销售考勤）", new DateOnly(2026, 10, 1), Nov(5)));
            await spans.InsertAsync(new EmployeeRuleSpan(Guid.NewGuid(), null, b.Id, "考勤组10（销售考勤）", new DateOnly(2026, 10, 20), Nov(4)));
            // 只登记对应、不生成分配：等同上线迁移后的状态
            await GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "考勤组10", sales, new DateOnly(2026, 10, 1), null));
            var closedRow = await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, a.Id, office.Id,
                new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), AssignmentSource.WeComRule, ruleId: null));
            var october = new AttendancePeriod(Guid.NewGuid(), null, "2026-10", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));
            october.Close(null, DateTime.UtcNow, 480);
            await GetRequiredService<IAttendancePeriodRepository>().InsertAsync(october);
            return (a.Id, b.Id, closedRow.Id);
        });
        var service = GetRequiredService<IRuleGroupMappingAppService>();
        var assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        var runs = GetRequiredService<IRecalculationRunRepository>();

        (await service.RegenerateAllAsync()).Items.ShouldBeEmpty();

        var rows = await WithUnitOfWorkAsync(() => assignments.GetListByEmployeesInRangeAsync(new[] { first, second }, DateOnly.MinValue, DateOnly.MaxValue));
        var wecom = rows.Where(r => r.Source == AssignmentSource.WeComRule).ToList();
        foreach (var employeeId in new[] { first, second })
        {
            var generated = wecom.Where(r => r.EmployeeId == employeeId && r.EffectiveDate >= Nov(1)).ShouldHaveSingleItem();
            (generated.AttendanceGroupId, generated.EffectiveDate, generated.ExpiryDate).ShouldBe((sales, Nov(1), (DateOnly?)null));
        }
        // 封账月份的分配原样保留，第二人在封账里的日子也不补
        var kept = wecom.Where(r => r.EffectiveDate < Nov(1)).ShouldHaveSingleItem();
        (kept.Id, kept.AttendanceGroupId, kept.EffectiveDate, kept.ExpiryDate).ShouldBe((closedRow, office.Id, new DateOnly(2026, 10, 1), (DateOnly?)new DateOnly(2026, 10, 31)));
        var queued = (await WithUnitOfWorkAsync(() => runs.GetPagedListAsync(0, 10))).ShouldHaveSingleItem();
        (queued.DateFrom, queued.DateTo).ShouldBe((Nov(1), Nov(5)));
        queued.EmployeeIds.ShouldBe(new[] { first, second }, ignoreOrder: true);

        // 再点一次：分配已与对应表一致，不写不入队
        (await service.RegenerateAllAsync()).Items.ShouldBeEmpty();
        var again = await WithUnitOfWorkAsync(() => assignments.GetListByEmployeesInRangeAsync(new[] { first, second }, DateOnly.MinValue, DateOnly.MaxValue));
        again.Where(r => r.Source == AssignmentSource.WeComRule).Select(r => (r.Id, r.EffectiveDate, r.ExpiryDate))
            .ShouldBe(wecom.Select(r => (r.Id, r.EffectiveDate, r.ExpiryDate)), ignoreOrder: true);
        (await WithUnitOfWorkAsync(() => runs.GetPagedListAsync(0, 10))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Wecom_rule_start_date_moves_generated_assignments_and_survives_a_reload()
    {
        // 对应表从 10-01 起（花名册 10 月要用），企微规则只从 11-01 起定组
        var sales = await CreateSalesGroupAsync();
        var employeeId = await WithUnitOfWorkAsync(async () =>
        {
            var employee = await GetRequiredService<IEmployeeRepository>().InsertAsync(new Employee(Guid.NewGuid(), null, "A201"));
            await GetRequiredService<IEmployeeRuleSpanRepository>().InsertAsync(new EmployeeRuleSpan(Guid.NewGuid(), null, employee.Id, "考勤组10（销售考勤）", new DateOnly(2026, 10, 1), Nov(5)));
            await GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "考勤组10", sales, new DateOnly(2026, 10, 1), null));
            return employee.Id;
        });
        var service = GetRequiredService<IRuleGroupMappingAppService>();
        var assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        await service.RegenerateAllAsync();

        (await service.UpdateSettingsAsync(new RuleMappingSettingsDto { WeComRuleFrom = Nov(1) })).Items.ShouldBeEmpty();

        (await service.GetSettingsAsync()).WeComRuleFrom.ShouldBe(Nov(1));
        var generated = (await WithUnitOfWorkAsync(() => assignments.GetListByEmployeeAsync(employeeId))).Where(a => a.Source == AssignmentSource.WeComRule).ShouldHaveSingleItem();
        (generated.AttendanceGroupId, generated.EffectiveDate).ShouldBe((sales, Nov(1)));

        // 清空即不限制：10 月重新按企微规则生成
        await service.UpdateSettingsAsync(new RuleMappingSettingsDto { WeComRuleFrom = null });
        (await WithUnitOfWorkAsync(() => assignments.GetListByEmployeeAsync(employeeId))).Where(a => a.Source == AssignmentSource.WeComRule)
            .Min(a => a.EffectiveDate).ShouldBe(new DateOnly(2026, 10, 1));
    }
}

public class RuleGroupMappingRegenerateAllFailure_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static DateOnly Nov(int day) => new(2026, 11, day);

    /// <summary>第二批起抛异常，模拟重建中途的基础设施故障。</summary>
    private class FailingAfterFirstBatchWriter : WeComRuleAssignmentWriter
    {
        private int _calls;

        public FailingAfterFirstBatchWriter(IEmployeeAssignmentRepository assignments, IEmployeeRuleSpanRepository spans, RuleNameMatcher ruleNames,
            IClosedPeriodGuard closedPeriods, ScheduleRegenerationRequester regeneration) : base(assignments, spans, ruleNames, closedPeriods, regeneration) { }

        public override Task<IReadOnlyList<Guid>> RegenerateAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, CancellationToken cancellationToken = default)
            => ++_calls > 1 ? throw new InvalidOperationException("batch failed") : base.RegenerateAsync(employeeIds, from, cancellationToken);
    }

    protected override void AfterAddApplication(IServiceCollection services)
        => services.Replace(ServiceDescriptor.Transient<WeComRuleAssignmentWriter, FailingAfterFirstBatchWriter>());

    [Fact]
    public async Task Failed_rebuild_still_queues_recalculation_for_committed_batches()
    {
        var employeeIds = await WithUnitOfWorkAsync(async () =>
        {
            var group = await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(
                new AttendanceGroup(Guid.NewGuid(), null, "SALES", "销售组", WorkPattern.Weekly(Guid.NewGuid(), Array.Empty<DayOfWeek>()), Array.Empty<OvertimeRule>()));
            await GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "考勤组10", group.Id, Nov(1), null));
            var ids = new List<Guid>();
            for (var i = 0; i <= AttendanceConsts.ScheduleRegenerationBatchSize; i++)
            {
                var employee = await GetRequiredService<IEmployeeRepository>().InsertAsync(new Employee(Guid.NewGuid(), null, $"B{i:000}"));
                await GetRequiredService<IEmployeeRuleSpanRepository>().InsertAsync(new EmployeeRuleSpan(Guid.NewGuid(), null, employee.Id, "考勤组10", Nov(1), Nov(5)));
                ids.Add(employee.Id);
            }
            return ids;
        });

        await Should.ThrowAsync<InvalidOperationException>(() => GetRequiredService<IRuleGroupMappingAppService>().RegenerateAllAsync());

        var run = (await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetPagedListAsync(0, 10))).ShouldHaveSingleItem();
        (run.DateFrom, run.DateTo).ShouldBe((Nov(1), Nov(5)));
        run.EmployeeIds.Count.ShouldBe(AttendanceConsts.ScheduleRegenerationBatchSize);
        run.EmployeeIds.ShouldBeSubsetOf(employeeIds);
    }
}
