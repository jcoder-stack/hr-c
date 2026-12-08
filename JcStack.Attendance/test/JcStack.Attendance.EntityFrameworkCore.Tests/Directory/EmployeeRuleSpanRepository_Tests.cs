using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Xunit;
using JcStack.Attendance.Import;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Directory;

public class EmployeeRuleSpanRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeRuleSpanRepository _spans;
    private readonly EmployeeRuleSpanManager _manager;

    public EmployeeRuleSpanRepository_Tests()
    {
        _spans = GetRequiredService<IEmployeeRuleSpanRepository>();
        _manager = GetRequiredService<EmployeeRuleSpanManager>();
    }

    private static DateOnly D(int day) => new(2026, 3, day);

    private static List<(DateOnly Date, string RuleName)> Days(string ruleName, int from, int to)
        => Enumerable.Range(from, to - from + 1).Select(d => (D(d), ruleName)).ToList();

    private Task RecordAsync(Guid batchId, Guid employeeId, IReadOnlyCollection<(DateOnly Date, string RuleName)> observations)
        => WithUnitOfWorkAsync(() => _manager.RecordManyAsync(batchId, ImportBatchOrigin.Upload,
            new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>> { [employeeId] = observations }));

    [Fact]
    public async Task Should_Persist_The_Merged_Spans_Of_Every_Employee_Across_Two_Batches()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => _manager.RecordManyAsync(Guid.NewGuid(), ImportBatchOrigin.Upload, new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>>
        {
            [first] = Days("A", 1, 10), [second] = Days("A", 1, 10)
        }));
        await WithUnitOfWorkAsync(() => _manager.RecordManyAsync(Guid.NewGuid(), ImportBatchOrigin.Upload, new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>>
        {
            [first] = [.. Days("A", 11, 12), .. Days("B", 13, 15)], [second] = Days("C", 5, 8)
        }));

        (await SpansOfAsync(first)).ShouldBe(new[] { ("A", D(1), D(12)), ("B", D(13), D(15)) });
        (await SpansOfAsync(second)).ShouldBe(new[] { ("A", D(1), D(4)), ("C", D(5), D(8)), ("A", D(9), D(10)) });
    }

    [Fact]
    public async Task Api_Observed_Dates_Skip_File_Imports_Excluded_Employees_And_Days_Outside_The_Range()
    {
        var (other, excluded) = (Guid.NewGuid(), Guid.NewGuid());
        var repository = GetRequiredService<IEmployeeRuleObservationRepository>();
        EmployeeRuleObservation Seen(Guid employeeId, int day, long? ruleId) => new(Guid.NewGuid(), null, Guid.NewGuid(), employeeId, D(day), "A", ruleId);
        await WithUnitOfWorkAsync(() => repository.InsertManyAsync(new[]
        {
            Seen(other, 1, 7), Seen(other, 2, 7), Seen(other, 2, 8), Seen(other, 3, null), Seen(excluded, 4, 7), Seen(other, 5, 7), Seen(other, 6, 7)
        }));

        (await WithUnitOfWorkAsync(() => repository.GetApiObservedDatesAsync(D(2), D(5), new[] { excluded }))).ShouldBe(new[] { D(2), D(5) }, ignoreOrder: true);
    }

    [Fact]
    public async Task A_Renamed_Rule_Keeps_Its_Group_Through_The_Rule_Id_Until_HR_Registers_The_New_Name()
    {
        var groupA = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "A", groupA, D(1), null)));
        var employeeId = Guid.NewGuid();
        // 接口同步：1–5 日规则叫「A（一）」，6 日起企微改名为「改名后」，规则 id 没变
        var observations = new List<(DateOnly Date, string RuleName)>([.. Days("A（一）", 1, 5), .. Days("改名后", 6, 10)]);
        await WithUnitOfWorkAsync(() => _manager.RecordManyAsync(Guid.NewGuid(), ImportBatchOrigin.Upload,
            new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>> { [employeeId] = observations },
            ruleIds: observations.ToDictionary(o => (employeeId, o.Date), _ => 7L)));

        (await WithUnitOfWorkAsync(() => _spans.GetRuleIdNamesAsync())).ShouldBe(new[] { (7L, "A（一）"), (7L, "改名后") }, ignoreOrder: true);
        var rows = await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeAssignmentRepository>().GetListByEmployeeAsync(employeeId));
        var weCom = rows.Where(a => a.Source == AssignmentSource.WeComRule).ToList();
        weCom.Select(a => a.AttendanceGroupId).Distinct().ShouldBe(new[] { groupA });
        weCom.ShouldContain(a => a.IsActiveOn(D(8)));
    }

    [Fact]
    public async Task Recording_Observations_Writes_WeCom_Rule_Assignments_And_Rollback_Removes_Them()
    {
        var groupA = Guid.NewGuid();
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(new RuleGroupMapping(Guid.NewGuid(), null, "A", groupA, D(1), null)));
        var employeeId = Guid.NewGuid();
        var assignments = GetRequiredService<IEmployeeAssignmentRepository>();

        var batchId = Guid.NewGuid();
        await RecordAsync(batchId, employeeId, [.. Days("A（一）", 1, 10), .. Days("未登记", 11, 15)]);

        (await WithUnitOfWorkAsync(() => assignments.GetListByEmployeeAsync(employeeId)))
            .Select(a => (a.Source, a.AttendanceGroupId, a.EffectiveDate, a.ExpiryDate))
            .ShouldBe(new[] { (AssignmentSource.WeComRule, groupA, D(1), (DateOnly?)D(10)) });

        // 回滚：先撤本批观测，再按剩余观测重并
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<IEmployeeRuleObservationRepository>().DeleteByBatchAsync(batchId);
            await _manager.RebuildAsync([employeeId], (D(1), D(15)), clearWindow: true);
        });

        (await WithUnitOfWorkAsync(() => assignments.GetListByEmployeeAsync(employeeId))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Should_Only_Return_Spans_Overlapping_The_Requested_Range()
    {
        var employeeId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        await RecordAsync(Guid.NewGuid(), employeeId, [.. Days("A", 1, 10), .. Days("B", 20, 25)]);
        await RecordAsync(Guid.NewGuid(), otherId, Days("C", 20, 25));

        var spans = await WithUnitOfWorkAsync(() => _spans.GetListByEmployeesInRangeAsync([employeeId], D(11), D(21)));
        spans.ShouldHaveSingleItem();
        spans[0].RuleName.ShouldBe("B");
    }

    private async Task<Guid> RecordBatchAsync(ImportBatchOrigin origin, Guid employeeId, IReadOnlyCollection<(DateOnly Date, string RuleName)> observations, long ruleId = 7)
    {
        var batchId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<IImportBatchRepository>().InsertAsync(new ImportBatch(batchId, null, ImportKind.Punch, "企微接口", false, origin), autoSave: true);
            await _manager.RecordManyAsync(batchId, origin, new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>> { [employeeId] = observations },
                ruleIds: observations.ToDictionary(o => (employeeId, o.Date), _ => ruleId));
        });
        return batchId;
    }

    private Task<List<EmployeeRuleObservation>> ObservationsOfAsync(Guid employeeId)
        => WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRuleObservationRepository>().GetListByEmployeesAsync([employeeId]));

    [Fact]
    public async Task A_Sync_That_Sees_The_Same_Rules_Again_Writes_No_Observations()
    {
        var employeeId = Guid.NewGuid();
        var first = await RecordBatchAsync(ImportBatchOrigin.Sync, employeeId, Days("A", 1, 10));
        await RecordBatchAsync(ImportBatchOrigin.Sync, employeeId, Days("A", 1, 10));

        (await ObservationsOfAsync(employeeId)).ShouldAllBe(o => o.ImportBatchId == first);
        (await ObservationsOfAsync(employeeId)).Count.ShouldBe(10);
        (await SpansOfAsync(employeeId)).ShouldBe(new[] { ("A", D(1), D(10)) });
    }

    [Fact]
    public async Task A_Sync_Writes_Only_The_Days_Whose_Rule_Changed()
    {
        var employeeId = Guid.NewGuid();
        await RecordBatchAsync(ImportBatchOrigin.Sync, employeeId, Days("A", 1, 10));
        var second = await RecordBatchAsync(ImportBatchOrigin.Sync, employeeId, [.. Days("A", 1, 5), .. Days("B", 6, 10)]);
        // 规则名没变、规则 id 变了也算变化
        var third = await RecordBatchAsync(ImportBatchOrigin.Sync, employeeId, [.. Days("A", 1, 5), .. Days("B", 6, 10)], ruleId: 8);

        var observations = await ObservationsOfAsync(employeeId);
        observations.Where(o => o.ImportBatchId == second).Select(o => o.Date).ShouldBe(Enumerable.Range(6, 5).Select(D));
        observations.Count(o => o.ImportBatchId == third).ShouldBe(10);
        (await SpansOfAsync(employeeId)).ShouldBe(new[] { ("A", D(1), D(5)), ("B", D(6), D(10)) });
    }

    [Fact]
    public async Task A_Sync_After_An_Upload_Still_Writes_So_Rolling_The_Upload_Back_Keeps_The_Synced_Rule()
    {
        var employeeId = Guid.NewGuid();
        await RecordBatchAsync(ImportBatchOrigin.Sync, employeeId, Days("A", 1, 3));
        var upload = await RecordBatchAsync(ImportBatchOrigin.Upload, employeeId, Days("B", 1, 3));
        // 与最新的上传观测相同也照写：上传被回滚后，这一天要靠这条同步观测
        await RecordBatchAsync(ImportBatchOrigin.Sync, employeeId, Days("B", 1, 3));

        (await ObservationsOfAsync(employeeId)).Count.ShouldBe(9);

        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<IEmployeeRuleObservationRepository>().DeleteByBatchAsync(upload);
            await _manager.RebuildAsync([employeeId], (D(1), D(3)), clearWindow: true);
        });
        (await SpansOfAsync(employeeId)).ShouldBe(new[] { ("B", D(1), D(3)) });
    }

    private async Task<List<(string RuleName, DateOnly From, DateOnly To)>> SpansOfAsync(Guid employeeId)
        => (await WithUnitOfWorkAsync(() => _spans.GetListByEmployeeAsync(employeeId)))
            .OrderBy(s => s.DateFrom).Select(s => (s.RuleName, s.DateFrom, s.DateTo)).ToList();
}
