using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class EmployeePeriodSummaryRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IEmployeePeriodSummaryRepository _summaries;
    public EmployeePeriodSummaryRepository_Tests() => _summaries = GetRequiredService<IEmployeePeriodSummaryRepository>();

    [Fact]
    public async Task Should_Apply_Detect_Changes_Persist_Leave_By_Type_And_Page_With_Sorting()
    {
        var periodId = Guid.NewGuid();
        var a = new EmployeePeriodSummary(Guid.NewGuid(), null, periodId, AttendanceTestData.EmployeeAId);
        var b = new EmployeePeriodSummary(Guid.NewGuid(), null, periodId, AttendanceTestData.EmployeeBId);
        var ra = new SummaryScenario().Workdays(22, new DateOnly(2026, 1, 1), d => d.Day == 1 ? SummaryScenario.WithRequests(SummaryScenario.Normal(180), SummaryScenario.Leave(LeaveType.Personal, 300)) : null).Run();
        var rb = new SummaryScenario().Workdays(22, new DateOnly(2026, 1, 1), d => d.Day <= 2 ? SummaryScenario.Result(new SummaryScenario.Seg(420, Absent: 60)) : null).Run();
        a.Apply(ra).ShouldBeTrue(); a.Apply(ra).ShouldBeFalse(); b.Apply(rb).ShouldBeTrue();
        await WithUnitOfWorkAsync(async () => { await _summaries.InsertAsync(a); await _summaries.InsertAsync(b); });

        var reloaded = await WithUnitOfWorkAsync(() => _summaries.FindAsync(periodId, AttendanceTestData.EmployeeAId));
        reloaded!.LeaveByType.Single().Minutes.ShouldBe(300); reloaded.Figures.LeaveDays.ShouldBe(0.63m); reloaded.Figures.OvertimeMinutes.ShouldBe(0);

        var query = new PeriodSummaryQuery { PeriodId = periodId, From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 1, 31) };
        var page = await WithUnitOfWorkAsync(() => _summaries.GetPagedListAsync(query, "IssueDays desc", 0, 10));
        page[0].EmployeeId.ShouldBe(AttendanceTestData.EmployeeBId);
        (await WithUnitOfWorkAsync(() => _summaries.GetCountAsync(query with { EmployeeIds = new[] { AttendanceTestData.EmployeeAId } }))).ShouldBe(1);

        await WithUnitOfWorkAsync(() => _summaries.DeleteByPeriodExceptAsync(periodId, new[] { AttendanceTestData.EmployeeAId }));
        (await WithUnitOfWorkAsync(() => _summaries.GetListByPeriodAsync(periodId))).Select(x => x.EmployeeId).ShouldBe(new[] { AttendanceTestData.EmployeeAId });
    }
}
