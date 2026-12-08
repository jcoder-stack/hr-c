using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>巡检按规则对应表逐日判断企微规则：未登记的日子报缺口，登记为忽略的日子只提示，企微规则压过花名册的日子报花名册不一致。</summary>
public class SetupIssueFinder_RuleMapping_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static DateOnly Aug(int day) => new(2026, 8, day);

    private Task<Guid> CreateGroupAsync(string name) => WithUnitOfWorkAsync(async () =>
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, name, name, WorkPattern.Weekly(Guid.NewGuid(), Array.Empty<DayOfWeek>()), Array.Empty<OvertimeRule>());
        await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group);
        return group.Id;
    });

    private Task<Guid> CreateEmployeeAsync(string name, string ruleName, DateOnly spanFrom, DateOnly spanTo, params (Guid GroupId, AssignmentSource Source)[] assignments)
        => WithUnitOfWorkAsync(async () =>
        {
            var employee = new Employee(Guid.NewGuid(), null, name);
            await GetRequiredService<IEmployeeRepository>().InsertAsync(employee);
            await GetRequiredService<IEmployeeRuleSpanRepository>().InsertAsync(new EmployeeRuleSpan(Guid.NewGuid(), null, employee.Id, ruleName, spanFrom, spanTo));
            foreach (var (groupId, source) in assignments)
                await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(
                    new EmployeeAssignment(Guid.NewGuid(), null, employee.Id, groupId, Aug(1), null, source, null));
            return employee.Id;
        });

    private Task MapAsync(string name, Guid? groupId, DateOnly from)
        => WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, name, groupId, from, null)));

    [Fact]
    public async Task Reports_Unregistered_Ignored_And_Roster_Mismatched_Days_From_The_Mapping()
    {
        var machining = await CreateGroupAsync("一车间组");
        var office = await CreateGroupAsync("职能组");
        // 销售规则 8/8 才登记：8/3–8/7 没有对应，那几天是缺口
        await MapAsync("考勤组10", office, Aug(8));
        await MapAsync("测试", null, new DateOnly(2026, 1, 1));
        await MapAsync("考勤组6", office, new DateOnly(2026, 1, 1));

        var unregistered = await CreateEmployeeAsync("销售", "考勤组10（销售考勤）", Aug(3), Aug(10), (machining, AssignmentSource.Manual));
        var ignored = await CreateEmployeeAsync("测试", "测试", Aug(15), Aug(15), (machining, AssignmentSource.Roster));
        var rosterMismatched = await CreateEmployeeAsync("职能", "考勤组6（职能考勤9点）（二）", Aug(1), Aug(31),
            (office, AssignmentSource.WeComRule), (machining, AssignmentSource.Roster));

        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", Aug(1), Aug(31));
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period));

        var items = (await WithUnitOfWorkAsync(() => GetRequiredService<SetupIssueFinder>().FindAsync(period, null, null))).Items;

        var unknown = items.Single(i => i.Type == SetupIssueType.UnknownRuleName);
        (unknown.EmployeeId, unknown.RuleName, unknown.GapFrom, unknown.GapTo).ShouldBe((unregistered, "考勤组10（销售考勤）", Aug(3), Aug(7)));

        // 只在 8/15 观测到一天，之后没有新的观测，沿用这条规则到周期末，与企微规则分配的生成同一口径
        var ignoredRow = items.Single(i => i.Type == SetupIssueType.IgnoredRuleName);
        (ignoredRow.EmployeeId, ignoredRow.RuleName, ignoredRow.GapFrom, ignoredRow.GapTo).ShouldBe((ignored, "测试", Aug(15), Aug(31)));

        // 销售 8/8 起对应到职能组、手工分配却是一车间组，那几天另有一行手工来源的不一致，这里只看花名册那一行
        var mismatch = items.Single(i => i.Type == SetupIssueType.AssignmentRuleMismatch && i.AssignedSource == AssignmentSource.Roster);
        (mismatch.EmployeeId, mismatch.GapFrom, mismatch.GapTo).ShouldBe((rosterMismatched, Aug(1), Aug(31)));
        mismatch.RuleName.ShouldBe("考勤组6（职能考勤9点）（二）");
        mismatch.AssignedGroupName.ShouldBe("一车间组");
    }
}
