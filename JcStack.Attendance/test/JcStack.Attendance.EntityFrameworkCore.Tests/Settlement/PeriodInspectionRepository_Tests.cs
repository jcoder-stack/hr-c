using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class PeriodInspectionRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IPeriodInspectionRepository _inspections;

    public PeriodInspectionRepository_Tests() => _inspections = GetRequiredService<IPeriodInspectionRepository>();

    [Fact]
    public async Task Should_Round_Trip_Counts_And_Overwrite_The_Snapshot()
    {
        var now = new DateTime(2026, 1, 15, 8, 0, 0, DateTimeKind.Utc);
        var snapshot = new PeriodInspection(Guid.NewGuid(), null, "2026-01");
        snapshot.Record(now, probeFailed: true, issueDays: 7, issueEmployees: 3,
            new Dictionary<AttendanceIssueFlags, int> { [AttendanceIssueFlags.Absent] = 5, [AttendanceIssueFlags.Late] = 2 },
            new Dictionary<SetupIssueType, int>
        {
            [SetupIssueType.NoAssignment] = 1,
            [SetupIssueType.UnknownRuleName] = 2,
            [SetupIssueType.AssignmentGap] = 0,
            [SetupIssueType.NoSchedule] = 4,
            [SetupIssueType.ScheduleBlocked] = 0,
            [SetupIssueType.ScheduleStale] = 3
        });
        await WithUnitOfWorkAsync(() => _inspections.InsertAsync(snapshot));

        var loaded = await WithUnitOfWorkAsync(() => _inspections.FindByCodeAsync("2026-01"));
        loaded.ShouldNotBeNull();
        loaded!.SetupIssueCounts[SetupIssueType.ScheduleStale].ShouldBe(3);
        loaded.SetupIssueCounts[SetupIssueType.AssignmentGap].ShouldBe(0);
        loaded.ProbeFailed.ShouldBeTrue();
        loaded.IssueDays.ShouldBe(7);
        loaded.IssueEmployees.ShouldBe(3);
        loaded.IssueTypeCounts[AttendanceIssueFlags.Absent].ShouldBe(5);
        loaded.IssueTypeCounts[AttendanceIssueFlags.MissingCheckIn].ShouldBe(0);
        loaded.InspectedAtUtc.ShouldBe(now);

        loaded.Record(now.AddHours(1), probeFailed: false, issueDays: 1, issueEmployees: 1,
            new Dictionary<AttendanceIssueFlags, int> { [AttendanceIssueFlags.Late] = 1 },
            new Dictionary<SetupIssueType, int> { [SetupIssueType.NoAssignment] = 9 });
        await WithUnitOfWorkAsync(() => _inspections.UpdateAsync(loaded));

        var reloaded = await WithUnitOfWorkAsync(() => _inspections.FindByCodeAsync("2026-01"));
        reloaded!.Id.ShouldBe(snapshot.Id);
        reloaded.ProbeFailed.ShouldBeFalse();
        reloaded.IssueDays.ShouldBe(1);
        reloaded.IssueEmployees.ShouldBe(1);
        reloaded.SetupIssueCounts[SetupIssueType.NoAssignment].ShouldBe(9);
        // 未提供的类型补 0，而不是沿用上一次快照的值
        reloaded.SetupIssueCounts[SetupIssueType.ScheduleStale].ShouldBe(0);
        reloaded.IssueTypeCounts[AttendanceIssueFlags.Late].ShouldBe(1);
        reloaded.IssueTypeCounts[AttendanceIssueFlags.Absent].ShouldBe(0);
    }

    [Fact]
    public async Task Stored_Counts_Missing_Newer_Types_Read_Back_As_Zero()
    {
        var snapshot = new PeriodInspection(Guid.NewGuid(), null, "2026-02");
        snapshot.Record(new DateTime(2026, 2, 15, 8, 0, 0, DateTimeKind.Utc), probeFailed: false, issueDays: 0, issueEmployees: 0,
            new Dictionary<AttendanceIssueFlags, int>(), new Dictionary<SetupIssueType, int>());
        await WithUnitOfWorkAsync(() => _inspections.InsertAsync(snapshot));
        // 新增类型之前写下的快照只有旧的几项计数
        await WithUnitOfWorkAsync(async () =>
        {
            var db = (DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync();
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"" + AttendanceDbProperties.DbTablePrefix + "PeriodInspections\" SET \"SetupIssueCounts\" = 'NoAssignment=1,LeftWithoutLeaveDate=2' WHERE \"Id\" = {0}",
                snapshot.Id);
        });

        var loaded = await WithUnitOfWorkAsync(() => _inspections.FindByCodeAsync("2026-02"));

        loaded!.SetupIssueCounts[SetupIssueType.NoAssignment].ShouldBe(1);
        loaded.SetupIssueCounts[SetupIssueType.RosterGroupUnmatched].ShouldBe(0);
        loaded.SetupIssueCounts[SetupIssueType.NotInRoster].ShouldBe(0);
        loaded.SetupIssueCounts[SetupIssueType.UnboundAccountSkipped].ShouldBe(0);
    }
}
