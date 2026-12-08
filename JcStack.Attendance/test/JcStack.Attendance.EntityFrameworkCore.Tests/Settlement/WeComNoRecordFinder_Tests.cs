using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Sync;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class WeComNoRecordFinder_Tests : WeComNoRecordTestBase
{
    private readonly WeComNoRecordFinder _finder;

    public WeComNoRecordFinder_Tests()
    {
        _finder = GetRequiredService<WeComNoRecordFinder>();
    }

    private static AttendancePeriod Period() => new(Guid.NewGuid(), null, "2025-12", new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31));

    private Task<WeComNoRecordResult> FindAsync(params Guid[] employeeIds)
        => WithUnitOfWorkAsync(() => _finder.FindAsync(Period(), employeeIds.Length == 0 ? null : employeeIds));

    private static DateOnly[] Dates(WeComNoRecordResult result, WeComNoRecordState state)
        => result.Days.Where(d => d.State == state).Select(d => d.Date).OrderBy(d => d).ToArray();

    [Fact]
    public async Task Finds_absences_without_report_and_drops_them_once_handled()
    {
        await SeedAsync();

        var found = await FindAsync();
        found.PendingPeople.ShouldBe(1);
        found.PendingDays.Select(d => (d.EmployeeId, d.Date)).ShouldBe(new[] { (B, Mon), (B, Tue) }, ignoreOrder: true);
        found.Pending.ShouldHaveSingleItem().ShouldSatisfyAllConditions(s => s.From.ShouldBe(Mon), s => s.To.ShouldBe(Tue), s => s.Ongoing.ShouldBeFalse());
        found.Confirmed.ShouldBeEmpty();

        var confirm = await CorrectAsync(Mon, new ConfirmPayload(AttendanceIssueFlags.Absent, 0, 0, 480));
        var confirmed = await FindAsync();
        Dates(confirmed, WeComNoRecordState.Pending).ShouldBe(new[] { Tue });
        confirmed.Confirmed.ShouldHaveSingleItem().Dates.ShouldBe(new[] { Mon });

        await WithUnitOfWorkAsync(async () =>
        {
            var corrections = GetRequiredService<ICorrectionRepository>();
            var stored = await corrections.GetAsync(confirm.Id);
            stored.Revoke(null, "测试用作废原因说明", DateTime.UtcNow);
            await corrections.UpdateAsync(stored);
        });
        Dates(await FindAsync(), WeComNoRecordState.Pending).ShouldBe(new[] { Mon, Tue });

        await CorrectAsync(Mon, new ExcuseDayPayload(AttendanceIssueFlags.Absent));
        var excused = await FindAsync();
        excused.Days.Select(d => d.Date).ShouldBe(new[] { Tue });

        // 文件导入的观测也说明企微有这一天
        await ObserveAsync(B, Tue, ruleId: null);
        (await FindAsync()).Days.ShouldBeEmpty();
    }

    [Fact]
    public async Task Days_only_file_imports_cover_are_not_judged()
    {
        await PresentAsync(B, "wecom-b");
        await ObserveAsync(A, Mon, ruleId: null);
        await DayAsync(B, Mon, 480, 0);
        await DayAsync(B, Tue, 0, 2);

        (await FindAsync()).Days.ShouldBeEmpty();
    }

    [Fact]
    public async Task Accounts_gone_from_contacts_are_left_to_the_leave_alert()
    {
        await SeedAsync();
        var gone = await PersonAsync("离开的人", "wecom-gone", missing: true);
        var neverSeen = await PersonAsync("没同步过的人", null);
        foreach (var id in new[] { gone, neverSeen })
        {
            await DayAsync(id, Mon, 480, 0);
            await DayAsync(id, Tue, 0, 2);
        }

        (await FindAsync()).PendingDays.Select(d => d.EmployeeId).Distinct().ShouldBe(new[] { B });
    }

    [Fact]
    public async Task Closed_period_returns_nothing()
    {
        await SeedAsync();
        var period = Period();
        period.Close(null, DateTime.UtcNow, 480);

        (await WithUnitOfWorkAsync(() => _finder.FindAsync(period))).Days.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unfinished_period_is_judged_only_through_yesterday()
    {
        var today = await WithUnitOfWorkAsync(() => GetRequiredService<PeriodManager>().GetTodayAsync());
        await PresentAsync(B, "wecom-b");
        foreach (var date in new[] { today.AddDays(-1), today })
        {
            await ObserveAsync(A, date);
            await DayAsync(B, date, 480, 0);
        }
        await DayAsync(B, today.AddDays(-2), 0, 2);
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-11", today.AddDays(-5), today.AddDays(5));

        (await WithUnitOfWorkAsync(() => _finder.FindAsync(period))).PendingDays.ShouldHaveSingleItem().Date.ShouldBe(today.AddDays(-1));
    }

    [Fact]
    public async Task Filtering_by_employee_gives_the_same_days()
    {
        await SeedAsync();
        var silent = await PersonAsync("整月没卡的人", "wecom-silent");
        await DayAsync(silent, Mon, 480, 0);
        await DayAsync(silent, Tue, 480, 0);
        // 日结果里没有卡，但打卡表里有（归属到别的周期等）：不算没登记
        var punched = await PersonAsync("只在打卡表有卡的人", "wecom-punched");
        await DayAsync(punched, Mon, 480, 0);
        await WithUnitOfWorkAsync(() => GetRequiredService<IPunchRecordRepository>().InsertAsync(
            new PunchRecord(Guid.NewGuid(), null, punched, new DateTime(2025, 12, 30, 1, 0, 0, DateTimeKind.Utc), PunchSource.WeCom, PunchKind.Normal, "punched-1", null, null)));

        var all = await FindAsync();
        all.Days.Select(d => d.EmployeeId).Distinct().ShouldBe(new[] { B, punched }, ignoreOrder: true);
        foreach (var id in new[] { B, silent, punched })
        {
            var one = await FindAsync(id);
            one.Days.ShouldBe(all.Days.Where(d => d.EmployeeId == id), ignoreOrder: true);
            one.Pending.Select(s => (s.EmployeeId, s.From, s.To, s.Ongoing)).ShouldBe(all.Pending.Where(s => s.EmployeeId == id).Select(s => (s.EmployeeId, s.From, s.To, s.Ongoing)));
        }
    }

    [Fact]
    public async Task Previous_rule_is_the_latest_before_the_span()
    {
        await ObserveAsync(B, Mon.AddDays(-5), "旧规则", 7);
        await ObserveAsync(B, Mon.AddDays(-1), "较晚的规则", 8);
        await ObserveAsync(B, Mon, "当天才有的规则", 9);
        await ObserveAsync(A, Tue, "段后的规则", 10);
        var spans = new[]
        {
            new WeComNoRecordSpan(B, null, Mon, Tue, false, new[] { Mon, Tue }),
            new WeComNoRecordSpan(B, null, Wed, Wed, true, new[] { Wed }),
            new WeComNoRecordSpan(A, null, Mon, Mon, false, new[] { Mon })
        };

        var rules = await WithUnitOfWorkAsync(() => _finder.PreviousRulesAsync(spans));

        rules.Count.ShouldBe(2);
        rules[(B, Mon)].ShouldBe(new WeComPreviousRule("较晚的规则", 8));
        rules[(B, Wed)].ShouldBe(new WeComPreviousRule("当天才有的规则", 9));
    }
}
