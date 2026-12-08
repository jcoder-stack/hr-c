using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using MiniExcelLibs;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>异常分析与考勤统计各一条贯通：异常分析按人天给出，连带应出勤、可能没登记；统计取汇总行，出勤率与个人页出勤卡一致。</summary>
public class AttendanceMetrics_Tests : WeComNoRecordTestBase
{
    private async Task PunchAsync(Guid employeeId, DateOnly date, params string[] times)
    {
        var punches = GetRequiredService<IPunchRecordRepository>();
        foreach (var time in times)
        {
            var parts = time.Split(':');
            var utc = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(int.Parse(parts[0]) * 60 + int.Parse(parts[1]) - 8 * 60);
            await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, utc, PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date:yyyy-MM-dd}|{time}", null, null)));
        }
    }

    [Fact]
    public async Task Issue_analysis_lists_person_days_and_statistics_match_the_employee_card()
    {
        var a = AttendanceTestData.EmployeeAId; var b = AttendanceTestData.EmployeeBId;
        var groupA = await SeedGroupAsync(a, new DateOnly(2025, 12, 1)); var groupB = await SeedGroupAsync(b, new DateOnly(2025, 12, 1));
        var december3 = new DateOnly(2025, 12, 3);
        await PunchAsync(a, new DateOnly(2025, 12, 1), "08:00", "17:30"); await PunchAsync(a, new DateOnly(2025, 12, 2), "08:00", "17:30"); await PunchAsync(a, december3, "08:10", "17:30");
        var periods = GetRequiredService<IPeriodAppService>();
        await periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await periods.SummarizeAsync("2025-12");

        var trend = await GetRequiredService<IIssueTrendAppService>().GetAsync("2025-12");
        var lateA = trend.Rows.Single(r => r.EmployeeId == a && r.Date == december3);
        lateA.AttendanceGroupId.ShouldBe(groupA); lateA.Flags.ShouldBe(AttendanceIssueFlags.Late); lateA.LateMinutes.ShouldBe(10);
        trend.Rows.Count(r => r.EmployeeId == b && r.Flags.HasFlag(AttendanceIssueFlags.Absent)).ShouldBe(23);
        trend.Scheduled.Where(x => x.AttendanceGroupId == groupA).Sum(x => x.Employees).ShouldBe(23);
        trend.Groups.Select(g => g.Id).ShouldBe(new[] { groupA, groupB }, ignoreOrder: true);
        // 只有一个人的异常不算集中，不给事实；整期没打过卡的人列进可能没登记，而不是只算反复
        trend.Facts.ShouldBeEmpty();
        trend.Silent.ShouldHaveSingleItem().ShouldSatisfyAllConditions(x => x.EmployeeId.ShouldBe(b), x => x.AbsentDays.ShouldBe(23), x => x.LastPunchTimeUtc.ShouldBeNull());
        trend.Previous.ShouldBeNull();

        var statistics = GetRequiredService<IAttendanceStatisticsAppService>();
        var input = new GetAttendanceStatisticsInput { Code = "2025-12" };
        var result = await statistics.GetAsync(input);
        var personA = result.People.Single(p => p.EmployeeId == a);
        personA.LateCount.ShouldBe(1);
        var card = (await GetRequiredService<IPeriodSummaryAppService>().GetEmployeeAsync("2025-12", a)).Summary.ReportFigures!;
        personA.Rate.ShouldBe(card.TotalDays!.Value / card.ScheduledDays);
        var total = result.Departments.Single(d => d.IsTotal);
        total.Headcount.ShouldBe(2);
        total.RateNumerator.ShouldBe(result.People.Sum(p => p.RateNumerator));
        var december = result.Months.Last();
        december.Selected.ShouldBeTrue(); december.IsClosed.ShouldBeFalse(); december.UnreviewedEmployees.ShouldBe(2);
        result.Months.Count.ShouldBe(AttendanceStatisticsConsts.MaxMonths);

        var file = await statistics.ExportAsync(input);
        var people = MiniExcel.Query(file.GetStream(), useHeaderRow: true, sheetName: "人员").ToList();
        people.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Missing_segment_and_scheduled_denominator_come_from_the_day_results()
    {
        var a = AttendanceTestData.EmployeeAId; var b = AttendanceTestData.EmployeeBId;
        var groupA = await SeedGroupAsync(a, new DateOnly(2025, 12, 1));
        await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = b, AttendanceGroupId = groupA, EffectiveDate = new DateOnly(2025, 12, 1) });
        var december3 = new DateOnly(2025, 12, 3);
        await PunchAsync(a, december3, "08:00"); await PunchAsync(b, december3, "08:00"); await PunchAsync(b, new DateOnly(2025, 12, 4), "08:00", "17:30");
        await GetRequiredService<IPeriodAppService>().RecalculateAsync("2025-12", new RecalculatePeriodInput());

        var trend = await GetRequiredService<IIssueTrendAppService>().GetAsync("2025-12");

        trend.Scheduled.Where(x => x.Date == december3).ShouldHaveSingleItem().Employees.ShouldBe(2);
        var facts = trend.Facts.Where(f => f.Date == december3 && f.Type == IssueAnalysisType.MissingPunch).ToList();
        facts.Single(f => f.Kind == IssueFactKind.MissingPunches).ShouldSatisfyAllConditions(f => f.Count.ShouldBe(2),
            f => f.MissingPunches.ShouldHaveSingleItem().IsCheckOut.ShouldBeTrue());
        facts.Single(f => f.Kind == IssueFactKind.PunchCount).ShouldSatisfyAllConditions(f => f.PunchCount.ShouldBe(1m), f => f.UsualPunchCount.ShouldBe(2m));
        trend.Silent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unfinished_month_counts_scheduled_days_only_through_yesterday()
    {
        var b = AttendanceTestData.EmployeeBId;
        var manager = GetRequiredService<PeriodManager>();
        var today = await WithUnitOfWorkAsync(() => manager.GetTodayAsync());
        var period = (await WithUnitOfWorkAsync(async () => (await manager.EnsurePeriodsAsync()).Single(p => p.DateFrom <= today && today <= p.DateTo)));
        await SeedGroupAsync(b, period.DateFrom);
        var periods = GetRequiredService<IPeriodAppService>();
        await periods.RecalculateAsync(period.Code, new RecalculatePeriodInput());
        await periods.SummarizeAsync(period.Code);

        var result = await GetRequiredService<IAttendanceStatisticsAppService>().GetAsync(new GetAttendanceStatisticsInput { Code = period.Code });

        var yesterday = today.AddDays(-1);
        result.Months.Last().AsOf.ShouldBe(yesterday);
        var weekdaysSoFar = Enumerable.Range(0, Math.Max(0, yesterday.DayNumber - period.DateFrom.DayNumber + 1))
            .Select(i => period.DateFrom.AddDays(i)).Count(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        result.People.Single(p => p.EmployeeId == b).RateDenominator.ShouldBe(weekdaysSoFar);
    }

    [Fact]
    public async Task Absences_without_a_wecom_report_are_counted_until_confirmed()
    {
        await SeedPeriodAsync();
        await SeedAsync();
        var other = await PersonAsync("同日缺日报的人", "wecom-other");
        await DayAsync(other, Mon, 480, 0); await DayAsync(other, Wed, 0, 2);

        async Task<int?> CountAsync() => (await GetRequiredService<IIssueTrendAppService>().GetAsync("2025-12")).Facts
            .SingleOrDefault(f => f.Date == Mon && f.Type == IssueAnalysisType.Absent && f.Kind == IssueFactKind.WeComNoRecord)?.Count;

        (await CountAsync()).ShouldBe(2);
        await CorrectAsync(Mon, new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480));
        (await CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Silent_people_show_since_when_wecom_has_no_report_of_them()
    {
        await SeedPeriodAsync();
        foreach (var date in new[] { Mon, Tue, Wed }) { await ObserveAsync(A, date); await DayAsync(A, date, 0, 2); }
        async Task<Guid> SilentAsync(string name, params DateOnly[] dates)
        {
            var id = await PersonAsync(name, null);
            foreach (var date in dates) await DayAsync(id, date, 480, 0);
            return id;
        }
        var stopped = await SilentAsync("中断", Mon, Tue, Wed); await ObserveAsync(stopped, Mon, ruleId: null);
        var stoppedBefore = await SilentAsync("上月中断", Tue, Wed); await ObserveAsync(stoppedBefore, Mon.AddDays(-3));
        var never = await SilentAsync("一直没有", Mon, Tue, Wed);
        var present = await SilentAsync("还在", Mon, Tue, Wed); await ObserveAsync(present, Wed);
        var notReported = await SilentAsync("日报未出", Wed.AddDays(1));

        var onRestDay = await SilentAsync("休息日没有", Mon); await ObserveAsync(onRestDay, Mon); await DayAsync(onRestDay, Tue, 480, 0, kind: DayKind.RestDay);

        var silent = (await GetRequiredService<IIssueTrendAppService>().GetAsync("2025-12")).Silent;

        silent.Select(x => (x.EmployeeId, x.WeComReportMissing, x.WeComReportMissingFrom)).ShouldBe(new[]
        {
            (stopped, true, (DateOnly?)Tue), (stoppedBefore, true, Mon.AddDays(-2)), (never, true, null), (present, false, null), (notReported, false, null), (onRestDay, false, null)
        }, ignoreOrder: true);
    }

    [Fact]
    public async Task Silent_person_reported_today_is_not_missing()
    {
        var today = await WithUnitOfWorkAsync(() => GetRequiredService<PeriodManager>().GetTodayAsync());
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>()
            .InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, "2025-12", today.AddDays(-3), today.AddDays(3))));
        var yesterday = today.AddDays(-1);
        await ObserveAsync(A, yesterday);
        await DayAsync(B, yesterday, 480, 0);
        await ObserveAsync(B, today);

        var trend = await GetRequiredService<IIssueTrendAppService>().GetAsync("2025-12");

        trend.AsOf.ShouldBe(yesterday);
        trend.Silent.ShouldHaveSingleItem().ShouldSatisfyAllConditions(x => x.EmployeeId.ShouldBe(B), x => x.WeComReportMissing.ShouldBeFalse());
    }

    private Task SeedPeriodAsync() => WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>()
        .InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, "2025-12", new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31))));
}
