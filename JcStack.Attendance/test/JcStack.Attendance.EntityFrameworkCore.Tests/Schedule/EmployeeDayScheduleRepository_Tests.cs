using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class EmployeeDayScheduleRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeeDayScheduleRepository _schedules;

    public EmployeeDayScheduleRepository_Tests()
    {
        _schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
    }

    private Task InsertScheduleDaysAsync(Guid employeeId, params DateOnly[] dates) => WithUnitOfWorkAsync(async () =>
    {
        foreach (var date in dates)
        {
            await _schedules.InsertAsync(new EmployeeDaySchedule(Guid.NewGuid(), null, employeeId, date,
                new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern,
                    date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8), date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(16))));
        }
    });

    [Fact]
    public async Task GetMaxScheduledDateAsync_Returns_The_Furthest_Date_Across_All_Given_Employees()
    {
        var ahead = Guid.NewGuid();
        var lagging = Guid.NewGuid();
        var withoutSchedule = Guid.NewGuid();
        await InsertScheduleDaysAsync(ahead, new DateOnly(2026, 3, 1));
        await InsertScheduleDaysAsync(ahead, new DateOnly(2026, 3, 10));
        await InsertScheduleDaysAsync(lagging, new DateOnly(2026, 3, 1));
        await InsertScheduleDaysAsync(lagging, new DateOnly(2026, 3, 5));

        // 直接对全部行取 MAX，不按员工分组取 MIN——这里要的是最远伸到哪天，不是「人人至少覆盖到哪天」；
        // 与 GetCoverageAsync 刻意不同，个别员工一行都没有不影响其他人的最远日期，不整体退化成 null
        (await WithUnitOfWorkAsync(() => _schedules.GetMaxScheduledDateAsync(new[] { ahead, lagging, withoutSchedule })))
            .ShouldBe(new DateOnly(2026, 3, 10));
        (await WithUnitOfWorkAsync(() => _schedules.GetMaxScheduledDateAsync(new[] { withoutSchedule, Guid.NewGuid() })))
            .ShouldBeNull();
    }

    [Fact]
    public async Task GetCoverageAsync_Reports_First_Last_And_Count_Within_The_Range_For_Employees_With_Rows()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var withoutRows = Guid.NewGuid();
        // a：2026-03-02..03-04 连续三天；b：2026-03-02 与 03-05，中间断开，另有一行落在范围外
        await InsertScheduleDaysAsync(a, new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 3), new DateOnly(2026, 3, 4));
        await InsertScheduleDaysAsync(b, new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 5), new DateOnly(2026, 4, 20));

        var coverage = await WithUnitOfWorkAsync(() => _schedules.GetCoverageAsync(new[] { a, b, withoutRows }, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31)));

        coverage.ShouldNotContain(c => c.EmployeeId == withoutRows);
        var ca = coverage.Single(c => c.EmployeeId == a);
        (ca.First, ca.Last, ca.DayCount).ShouldBe((new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 4), 3));
        var cb = coverage.Single(c => c.EmployeeId == b);
        (cb.First, cb.Last, cb.DayCount).ShouldBe((new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 5), 2));
    }

    private static ScheduleDecision ShiftedDecision(EmployeeDaySchedule row) =>
        new(row.Kind, row.AttendanceGroupId!.Value, row.ShiftId, row.AssignmentSource, row.DecidedBy, row.WindowStartUtc.AddHours(1), row.WindowEndUtc.AddHours(1));

    [Fact]
    public async Task UpdateAsync_Persists_A_Row_Loaded_In_Another_Unit_Of_Work()
    {
        var employeeId = Guid.NewGuid();
        var date = new DateOnly(2026, 3, 2);
        await InsertScheduleDaysAsync(employeeId, date);
        var row = (await WithUnitOfWorkAsync(() => _schedules.GetListAsync(employeeId, date, date))).Single();
        var expectedEnd = row.WindowEndUtc.AddHours(1);
        row.Apply(ShiftedDecision(row)).ShouldBeTrue();

        await WithUnitOfWorkAsync(() => _schedules.UpdateAsync(row));

        (await WithUnitOfWorkAsync(() => _schedules.GetListAsync(employeeId, date, date))).Single().WindowEndUtc.ShouldBe(expectedEnd);
    }

    /// <summary>排班生成在一个工作单元里跟踪上万行、逐行 UpdateAsync；每次更新若对全部已跟踪实体做一遍 DetectChanges，整体就是平方级。</summary>
    [Fact]
    public async Task UpdateAsync_On_A_Tracked_Row_Does_Not_Scan_All_Tracked_Entities()
    {
        var employeeId = Guid.NewGuid();
        var dates = Enumerable.Range(0, 5).Select(i => new DateOnly(2026, 3, 2).AddDays(i)).ToArray();
        await InsertScheduleDaysAsync(employeeId, dates);

        var fullScans = 0;
        var scansDuringUpdates = 0;
        await WithUnitOfWorkAsync(async () =>
        {
            var db = (DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync();
            var rows = await _schedules.GetListAsync(employeeId, dates[0], dates[^1]);
            db.ChangeTracker.DetectingAllChanges += (_, _) => fullScans++;
            foreach (var row in rows)
            {
                row.Apply(ShiftedDecision(row));
                await _schedules.UpdateAsync(row);
            }
            // 工作单元提交时的 SaveChanges 本来就要扫一遍，不计入
            scansDuringUpdates = fullScans;
        });

        scansDuringUpdates.ShouldBe(0);
        (await WithUnitOfWorkAsync(() => _schedules.GetListAsync(employeeId, dates[0], dates[^1])))
            .ShouldAllBe(r => r.WindowEndUtc == r.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(17));
    }
}
