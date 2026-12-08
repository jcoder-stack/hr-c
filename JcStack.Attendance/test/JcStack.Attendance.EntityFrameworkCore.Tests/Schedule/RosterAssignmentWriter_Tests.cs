using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class RosterAssignmentWriter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly July = new(2026, 7, 1);
    private readonly RosterAssignmentWriter _writer;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IAttendancePeriodRepository _periods;

    public RosterAssignmentWriter_Tests()
    {
        _writer = GetRequiredService<RosterAssignmentWriter>();
        _assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        _groups = GetRequiredService<IAttendanceGroupRepository>();
        _periods = GetRequiredService<IAttendancePeriodRepository>();
    }

    private Task<Guid> CreateGroupAsync(string name) => WithUnitOfWorkAsync(async () =>
    {
        var group = new AttendanceGroup(Guid.NewGuid(), null, name, name, WorkPattern.Weekly(Guid.NewGuid(), Array.Empty<DayOfWeek>()), Array.Empty<OvertimeRule>());
        await _groups.InsertAsync(group);
        // 花名册组名按规则对应表解析
        await GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, name, group.Id, new DateOnly(2026, 1, 1), null));
        return group.Id;
    });

    private Task ClosePeriodAsync(DateOnly from, DateOnly to) => WithUnitOfWorkAsync(async () =>
    {
        var period = new AttendancePeriod(Guid.NewGuid(), null, $"{from:yyyy-MM}", from, to);
        period.Close(null, DateTime.UtcNow, 480);
        await _periods.InsertAsync(period);
    });

    /// <summary>只登记一条 HR 花名册批次，不写任何分配：让 FindLatestHrRosterMonthAsync 看到某个月已经导过，
    /// 供「补导较早月份」的用例摆出「更晚月份已导入」的前提，写法照搬 HrRosterImporter_Tests.MarkMonthImportedAsync。</summary>
    private async Task MarkMonthImportedAsync(DateOnly month)
    {
        var manager = GetRequiredService<ImportBatchManager>();
        var batches = GetRequiredService<IImportBatchRepository>();
        var batch = manager.Create(ImportKind.HrRoster, "hr-roster.xlsx", dryRun: false);
        manager.Record(batch, Array.Empty<ImportOutcome>(), month, month.AddMonths(1).AddDays(-1));
        await WithUnitOfWorkAsync(() => batches.InsertAsync(batch, autoSave: true));
    }

    [Fact]
    public async Task Writes_Roster_Assignments_Matched_By_Group_Name_Unless_Dry_Run()
    {
        var group = await CreateGroupAsync("考勤组2");
        var employeeId = Guid.NewGuid();
        var members = new[] { new RosterMember(employeeId, "考勤组2", new DateOnly(2025, 1, 1), null) };

        await WithUnitOfWorkAsync(() => _writer.ApplyAsync(July, members, Guid.NewGuid(), dryRun: true));
        (await WithUnitOfWorkAsync(() => _assignments.GetListByEmployeeAsync(employeeId))).ShouldBeEmpty();

        var outcome = await WithUnitOfWorkAsync(() => _writer.ApplyAsync(July, members, Guid.NewGuid(), dryRun: false));

        var row = (await WithUnitOfWorkAsync(() => _assignments.GetListByEmployeeAsync(employeeId))).ShouldHaveSingleItem();
        row.Source.ShouldBe(AssignmentSource.Roster);
        row.AttendanceGroupId.ShouldBe(group);
        row.EffectiveDate.ShouldBe(July);
        row.ExpiryDate.ShouldBeNull();
        outcome.AffectedEmployeeIds.ShouldBe(new[] { employeeId });
    }

    [Fact]
    public async Task Closed_Month_Is_Skipped_With_A_Warning()
    {
        await CreateGroupAsync("考勤组2");
        await ClosePeriodAsync(July, new DateOnly(2026, 7, 31));
        var employeeId = Guid.NewGuid();

        var outcome = await WithUnitOfWorkAsync(() => _writer.ApplyAsync(July, new[] { new RosterMember(employeeId, "考勤组2", new DateOnly(2025, 1, 1), null) }, Guid.NewGuid(), false));

        (await WithUnitOfWorkAsync(() => _assignments.GetListByEmployeeAsync(employeeId))).ShouldBeEmpty();
        outcome.Warnings.ShouldHaveSingleItem().Message!.ShouldContain("2026-07");
    }

    [Fact]
    public async Task Month_Change_That_Shrinks_One_Row_And_Extends_Another_Leaves_A_Consistent_Timeline()
    {
        // 先摆出「10 月已导过」的前提，让 6-9 月的每次导入都当自己不是最新月，段都按当月封口
        var groupX = await CreateGroupAsync("X组");
        var groupY = await CreateGroupAsync("Y组");
        await MarkMonthImportedAsync(new DateOnly(2026, 10, 1));
        var employeeId = Guid.NewGuid();
        var hire = new DateOnly(2025, 1, 1);

        await WithUnitOfWorkAsync(() => _writer.ApplyAsync(new DateOnly(2026, 6, 1), new[] { new RosterMember(employeeId, "X组", hire, null) }, Guid.NewGuid(), false));
        await WithUnitOfWorkAsync(() => _writer.ApplyAsync(new DateOnly(2026, 7, 1), new[] { new RosterMember(employeeId, "Y组", hire, null) }, Guid.NewGuid(), false));
        await WithUnitOfWorkAsync(() => _writer.ApplyAsync(new DateOnly(2026, 8, 1), new[] { new RosterMember(employeeId, "Y组", hire, null) }, Guid.NewGuid(), false));
        await WithUnitOfWorkAsync(() => _writer.ApplyAsync(new DateOnly(2026, 9, 1), new[] { new RosterMember(employeeId, "Y组", hire, null) }, Guid.NewGuid(), false));
        // 此时：X组 6/1-6/30，Y组 7/1-9/30——重新导入 7 月为 X 组会把 X 组那行扩到 7 月底（扩大），
        // 同时把 Y 组那行的起点推到 8 月（缩小）；缩小必须先落库，否则扩大瞬间会和 Y 组旧区间的 7 月重叠
        await WithUnitOfWorkAsync(() => _writer.ApplyAsync(new DateOnly(2026, 7, 1), new[] { new RosterMember(employeeId, "X组", hire, null) }, Guid.NewGuid(), false));

        var rows = (await WithUnitOfWorkAsync(() => _assignments.GetListByEmployeeAsync(employeeId))).OrderBy(r => r.EffectiveDate).ToList();
        rows.Count.ShouldBe(2);
        rows[0].AttendanceGroupId.ShouldBe(groupX);
        rows[0].EffectiveDate.ShouldBe(new DateOnly(2026, 6, 1));
        rows[0].ExpiryDate.ShouldBe(new DateOnly(2026, 7, 31));
        rows[1].AttendanceGroupId.ShouldBe(groupY);
        rows[1].EffectiveDate.ShouldBe(new DateOnly(2026, 8, 1));
        rows[1].ExpiryDate.ShouldBe(new DateOnly(2026, 9, 30));
        rows.ShouldAllBe(r => r.Source == AssignmentSource.Roster);
    }
}
