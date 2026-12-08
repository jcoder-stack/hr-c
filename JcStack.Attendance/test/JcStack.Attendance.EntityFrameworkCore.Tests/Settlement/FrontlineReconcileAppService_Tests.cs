using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class FrontlineReconcileAppService_Tests : PeriodTestBase
{
    private const string Code = "2025-12";
    private static readonly DateOnly Dec2 = new(2025, 12, 2);
    private static readonly DateOnly Dec3 = new(2025, 12, 3);
    private readonly IFrontlineReconcileAppService _reconcile;
    private readonly IPeriodAppService _periods;
    private readonly IImportAppService _imports;

    public FrontlineReconcileAppService_Tests()
    {
        _reconcile = GetRequiredService<IFrontlineReconcileAppService>();
        _periods = GetRequiredService<IPeriodAppService>();
        _imports = GetRequiredService<IImportAppService>();
    }

    /// <summary>文员表：12/1 是星期一；张三 1–3 号各记 8 小时，另有一个系统里没有的人。</summary>
    private static ImportFileInput Upload(bool withOvertimeRow = false, bool withSaturday = false)
    {
        var header = new object[] { "NO.", "姓名", "日期" }.Concat(Enumerable.Range(1, 31).Select(d => (object)d.ToString())).Append("事假/(小时)").ToArray();
        var weekday = new object[] { "", "", "星期", "一" }.Concat(Enumerable.Repeat((object)"", 29)).ToArray();
        object[] Person(string name, bool saturday = false) => new object[] { "1", name, "正班时长", "8", "8", "8", "", "", saturday ? "8" : "" }
            .Concat(Enumerable.Repeat((object)"", 25)).Append("").ToArray();
        var rows = new List<object[]> { new object[] { "2025年12月考勤统计表" }, header, weekday, Person(AttendanceTestData.EmployeeAName, withSaturday) };
        if (withOvertimeRow) rows.Add(new object[] { "", "", "加班时长", "2" });
        rows.Add(Person("王五"));
        var width = rows.Max(r => r.Length);
        var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows.Select(r => Enumerable.Range(0, width).ToDictionary(i => $"c{i}", i => i < r.Length ? r[i] : "")).ToList(), printHeader: false, sheetName: "12月");
        stream.Position = 0;
        return new ImportFileInput { Kind = ImportKind.FrontlineSheet, Month = new DateOnly(2025, 12, 1), File = new RemoteStreamContent(stream, "仓储物流.xlsx") };
    }

    private async Task PunchAsync(DateOnly date, params string[] times)
    {
        var punches = GetRequiredService<IPunchRecordRepository>();
        foreach (var time in times)
        {
            var utc = date.ToDateTime(TimeOnly.Parse(time), DateTimeKind.Utc).AddHours(-8);
            await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, utc, PunchSource.WeCom, PunchKind.Normal, $"a|{date:yyyy-MM-dd}|{time}", null, null)));
        }
    }

    private async Task<FrontlineReconcileResultDto> ImportAsync(ImportFileInput input)
    {
        (await _imports.ImportAsync(input)).Status.ShouldBe(ImportBatchStatus.Imported);
        return await _reconcile.GetAsync(Code);
    }

    private async Task<FrontlinePersonDto> ZhangSanAsync()
    {
        var result = await ImportAsync(Upload());
        result.OnlyInSheet.ShouldHaveSingleItem().Reason.ShouldBe("NotFound");
        return result.People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId);
    }

    private static FrontlineDecisionBatchInput Choose(DateOnly date, FrontlineDecision decision)
        => new() { Items = { new FrontlineDecisionInput { EmployeeId = AttendanceTestData.EmployeeAId, Date = date, Decision = decision, Hours = 8m, Marks = ClerkMarks.None, Text = "8", Source = "仓储物流.xlsx·12月" } } };

    private async Task RecalculateAsync()
    {
        await _periods.RecalculateAsync(Code, new RecalculatePeriodInput());
        await _periods.SummarizeAsync(Code);
    }

    [Fact]
    public async Task Choices_survive_recalculation_and_can_be_revoked()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await PunchAsync(new DateOnly(2025, 12, 1), "08:00", "17:30");
        await PunchAsync(Dec3, "08:30", "17:30");
        await RecalculateAsync();

        (await _reconcile.GetAsync(Code)).Files.ShouldBeEmpty();
        var before = await ZhangSanAsync();
        before.Days.Where(d => d.Issues != FrontlineDayIssue.None).Select(d => (d.Date, d.Issues)).ShouldBe(new[]
        {
            (Dec2, FrontlineDayIssue.Hours),
            (Dec3, FrontlineDayIssue.Hours)
        });
        before.PendingDays.ShouldBe(2);

        await _reconcile.DecideAsync(Code, Choose(Dec2, FrontlineDecision.UseClerk));
        await _reconcile.DecideAsync(Code, Choose(Dec3, FrontlineDecision.KeepSystem));
        await RecalculateAsync();

        var after = await ZhangSanAsync();
        var dec2 = after.Days.Single(d => d.Date == Dec2);
        dec2.Decision.ShouldBe(FrontlineDecision.UseClerk);
        dec2.Issues.ShouldBe(FrontlineDayIssue.None);
        dec2.OurHours.ShouldBe(8m);
        after.Days.Single(d => d.Date == Dec3).Decision.ShouldBe(FrontlineDecision.KeepSystem);
        after.PendingDays.ShouldBe(0);

        await _reconcile.RevokeAsync(Code, new FrontlineRevokeInput { EmployeeId = AttendanceTestData.EmployeeAId, Date = Dec2 });
        await RecalculateAsync();

        // 不用重新导入：读回导入的文员表内容，与重算后的系统现比
        var reopened = await _reconcile.GetAsync(Code);
        reopened.Files.ShouldHaveSingleItem().FileName.ShouldBe("仓储物流.xlsx");
        var revoked = reopened.People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.Single(d => d.Date == Dec2);
        revoked.Decision.ShouldBe(FrontlineDecision.None);
        revoked.Issues.ShouldBe(FrontlineDayIssue.Hours);
    }

    [Fact]
    public async Task Reimporting_a_file_replaces_it_and_rolling_back_takes_it_out()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await RecalculateAsync();

        var first = await _imports.ImportAsync(Upload());
        var second = await _imports.ImportAsync(Upload());
        (await _reconcile.GetAsync(Code)).Files.ShouldHaveSingleItem().ImportBatchId.ShouldBe(second.Id);

        // 回滚任意一批都行；拿掉新的那份，回到更早的同名批次
        await _imports.RollbackAsync(second.Id);
        (await _reconcile.GetAsync(Code)).Files.ShouldHaveSingleItem().ImportBatchId.ShouldBe(first.Id);

        await _imports.RollbackAsync(first.Id);
        (await _reconcile.GetCountsAsync(Code)).Imported.ShouldBeFalse();
    }

    /// <summary>文员加班行进加班核对当第三个依据，定一次两边一起消掉；一线工作台按人汇总。</summary>
    [Fact]
    public async Task The_clerk_overtime_row_is_a_review_basis_and_one_decision_clears_both()
    {
        var dec1 = new DateOnly(2025, 12, 1);
        await CountOvertimeAsync(dec1);
        var employees = GetRequiredService<Directory.IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () => await employees.UpdateAsync((await employees.GetAsync(AttendanceTestData.EmployeeAId)).SetPayType(Directory.PayType.GeneralHourly), autoSave: true));
        await PunchAsync(dec1, "08:00", "19:00");
        await RecalculateAsync();
        (await _imports.ImportAsync(Upload(withOvertimeRow: true))).Status.ShouldBe(ImportBatchStatus.Imported);

        // 系统 1 小时、没申请、文员 2 小时：待核对且与文员表不符
        var overtime = GetRequiredService<IOvertimeReviewAppService>();
        var row = (await overtime.GetListAsync(Code, new GetOvertimeReviewsInput { ClerkMismatch = true, Frontline = true })).Items.ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(r => r.Date.ShouldBe(dec1), r => r.ClerkMinutes.ShouldBe(120), r => r.Pending.ShouldBeTrue(), r => r.ThreeWay.ShouldBe(OvertimeThreeWay.Unrequested));
        // 三方分类的筛选、计数与按人合计里的文员数；批量按分类定只碰这一类
        var grouped = await overtime.GetListAsync(Code, new GetOvertimeReviewsInput { ThreeWay = OvertimeThreeWay.Unrequested, Frontline = true, ByEmployee = true });
        grouped.Items.ShouldHaveSingleItem();
        grouped.Groups.ShouldNotBeNull().ShouldHaveSingleItem().ClerkMinutes.ShouldBe(120);
        grouped.ThreeWayCounts.ShouldHaveSingleItem().ShouldSatisfyAllConditions(c => c.ThreeWay.ShouldBe(OvertimeThreeWay.Unrequested), c => c.Count.ShouldBe(1));
        (await overtime.GetListAsync(Code, new GetOvertimeReviewsInput { ThreeWay = OvertimeThreeWay.ClerkDiffers, Frontline = true })).Items.ShouldBeEmpty();
        (await overtime.ResolveFilteredAsync(Code, new ResolveFilteredOvertimeReviewsInput { ThreeWay = OvertimeThreeWay.ClerkDiffers, Frontline = true, Basis = OvertimeDecisionBasis.System }))
            .ResolvedCount.ShouldBe(0);
        var workbench = GetRequiredService<IFrontlineWorkbenchAppService>();
        var before = (await workbench.GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId);
        before.ShouldSatisfyAllConditions(p => p.OvertimeClerk.ShouldBe(2m), p => p.OvertimeRequested.ShouldBeNull(), p => p.OvertimePending.ShouldBe(1), p => p.DecidedDays.ShouldBe(0));

        await overtime.ResolveAsync(Code, new ResolveOvertimeReviewsInput
        {
            Days = { new OvertimeReviewDayKeyDto { EmployeeId = AttendanceTestData.EmployeeAId, Date = dec1 } }, Basis = OvertimeDecisionBasis.Clerk
        });

        var decided = (await overtime.GetListAsync(Code, new GetOvertimeReviewsInput { Frontline = true })).Items.Single(i => i.Date == dec1);
        decided.ShouldSatisfyAllConditions(r => r.EffectiveMinutes.ShouldBe(120), r => r.Basis.ShouldBe(OvertimeDecisionBasis.Clerk), r => r.ClerkMismatch.ShouldBeFalse(), r => r.Pending.ShouldBeFalse());
        var day = (await _reconcile.GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.Single(d => d.Date == dec1);
        day.ShouldSatisfyAllConditions(d => d.Issues.ShouldBe(FrontlineDayIssue.None), d => d.OvertimeBasis.ShouldBe(OvertimeDecisionBasis.Clerk), d => d.OurOvertimeHours.ShouldBe(2m));
        // 定过的加班天从待处理挪到已处理，计入复核进度
        var after = (await workbench.GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId);
        after.OvertimePending.ShouldBe(0);
        after.DecidedDays.ShouldBe(1);
    }

    [Fact]
    public async Task Clerk_overtime_matching_the_punches_counts_without_review()
    {
        var dec1 = new DateOnly(2025, 12, 1);
        await CountOvertimeAsync(dec1);
        var employees = GetRequiredService<Directory.IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () => await employees.UpdateAsync((await employees.GetAsync(AttendanceTestData.EmployeeAId)).SetPayType(Directory.PayType.GeneralHourly), autoSave: true));
        await PunchAsync(dec1, "08:00", "20:00");
        await RecalculateAsync();
        (await _imports.ImportAsync(Upload(withOvertimeRow: true))).Status.ShouldBe(ImportBatchStatus.Imported);
        await _periods.SummarizeAsync(Code);

        // 系统 2 小时、没申请、文员 2 小时：不用核对，按系统计入月报
        var row = (await GetRequiredService<IOvertimeReviewAppService>().GetListAsync(Code, new GetOvertimeReviewsInput { Frontline = true })).Items.Single(i => i.Date == dec1);
        row.ShouldSatisfyAllConditions(r => r.Pending.ShouldBeFalse(), r => r.EffectiveMinutes.ShouldBe(120), r => r.ClerkMismatch.ShouldBeFalse());
        (await _reconcile.GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.Single(d => d.Date == dec1).Issues.ShouldBe(FrontlineDayIssue.None);
        (await GetRequiredService<IPeriodSummaryAppService>().GetEmployeeAsync(Code, AttendanceTestData.EmployeeAId)).Summary.OvertimeMinutes.ShouldBe(120);
    }

    private async Task CountOvertimeAsync(DateOnly from)
    {
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId, from);
        var groups = GetRequiredService<IAttendanceGroupRepository>(); var shifts = GetRequiredService<IShiftRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var group = await groups.GetAsync(groupId);
            foreach (var shift in await shifts.GetListByIdsAsync(group.WorkPattern.ReferencedShiftIds))
                await shifts.UpdateAsync(shift.SetOvertimeStartTime(new TimeSpan(18, 0, 0)));
            await groups.UpdateAsync(group.SetOvertimeEnabled(true));
        });
    }

    [Fact]
    public async Task Taking_the_clerk_on_a_rest_day_schedules_a_workday_that_goes_with_the_choice()
    {
        var saturday = new DateOnly(2025, 12, 6);
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await PunchAsync(saturday, "08:00", "17:30");
        await RecalculateAsync();
        var actualBefore = await ActualWorkDaysAsync();

        var offered = (await ImportAsync(Upload(withSaturday: true))).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.Single(d => d.Date == saturday);
        offered.ShouldSatisfyAllConditions(d => d.CanUseClerk.ShouldBeTrue(), d => d.ClerkAddsWorkday.ShouldBeTrue(), d => d.ClerkUnavailable.ShouldBe(ClerkChoiceUnavailable.None));

        await _reconcile.DecideAsync(Code, ChooseClerk(saturday));
        (await ScheduleOverrideAsync(saturday))!.ShouldSatisfyAllConditions(
            o => o.Kind.ShouldBe(ScheduleOverrideKind.ScheduledWorkday), o => o.CorrectionId.ShouldNotBeNull());
        await RecalculateAsync();

        var taken = (await _reconcile.GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.Single(d => d.Date == saturday);
        taken.ShouldSatisfyAllConditions(d => d.Decision.ShouldBe(FrontlineDecision.UseClerk), d => d.OurDayKind.ShouldBe(DayKind.ScheduledWorkday), d => d.OurHours.ShouldBe(8m),
            d => d.Issues.ShouldBe(FrontlineDayIssue.None), d => d.CanUseClerk.ShouldBeTrue());
        (await ActualWorkDaysAsync()).ShouldBe(actualBefore + 1);

        // 解除选择：排上的班一并撤掉，这天回到休息日
        await _reconcile.RevokeAsync(Code, new FrontlineRevokeInput { EmployeeId = AttendanceTestData.EmployeeAId, Date = saturday });
        (await ScheduleOverrideAsync(saturday)).ShouldBeNull();
        await RecalculateAsync();
        (await ActualWorkDaysAsync()).ShouldBe(actualBefore);

        // HR 在排班页删掉排上的班：选择随之失效，回到待处理
        await _reconcile.DecideAsync(Code, ChooseClerk(saturday));
        await GetRequiredService<IScheduleOverrideAppService>().DeleteAsync((await ScheduleOverrideAsync(saturday))!.Id);
        await RecalculateAsync();
        var dropped = (await _reconcile.GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.Single(d => d.Date == saturday);
        dropped.ShouldSatisfyAllConditions(d => d.Decision.ShouldBe(FrontlineDecision.None), d => d.OurDayKind.ShouldBe(DayKind.RestDay));

        // HR 在排班页改排这天（仍上班）：排班归 HR，选择失效；之后不会因为撤选择删掉 HR 的覆盖
        await _reconcile.DecideAsync(Code, ChooseClerk(saturday));
        var linked = (await ScheduleOverrideAsync(saturday))!;
        await GetRequiredService<IScheduleOverrideAppService>().CreateBatchAsync(new BatchScheduleOverrideDto
        {
            Scope = ScheduleOverrideScope.Employee, TargetIds = { AttendanceTestData.EmployeeAId }, From = saturday, To = saturday,
            Kind = ScheduleOverrideKind.ScheduledWorkday, ShiftId = linked.ShiftId, Reason = "HR 改排"
        });
        (await ScheduleOverrideAsync(saturday))!.CorrectionId.ShouldBeNull();
        await RecalculateAsync();
        var takenOver = (await _reconcile.GetAsync(Code)).People.Single(p => p.EmployeeId == AttendanceTestData.EmployeeAId).Days.Single(d => d.Date == saturday);
        takenOver.ShouldSatisfyAllConditions(d => d.Decision.ShouldBe(FrontlineDecision.None), d => d.OurDayKind.ShouldBe(DayKind.ScheduledWorkday));
    }

    private static FrontlineDecisionBatchInput ChooseClerk(DateOnly date)
        => new() { Items = { new FrontlineDecisionInput { EmployeeId = AttendanceTestData.EmployeeAId, Date = date, Decision = FrontlineDecision.UseClerk, Hours = 8m, Marks = ClerkMarks.None, Text = "8", Source = "仓储物流.xlsx·12月" } } };

    private Task<ScheduleOverride?> ScheduleOverrideAsync(DateOnly date)
        => WithUnitOfWorkAsync(() => GetRequiredService<IScheduleOverrideRepository>().FindAsync(ScheduleOverrideScope.Employee, AttendanceTestData.EmployeeAId, date));

    private Task<decimal> ActualWorkDaysAsync() => WithUnitOfWorkAsync(async () =>
    {
        var period = (await GetRequiredService<IAttendancePeriodRepository>().FindByCodeAsync(Code))!;
        return (await GetRequiredService<IEmployeePeriodSummaryRepository>().FindAsync(period.Id, AttendanceTestData.EmployeeAId))!.Figures.ActualWorkDays;
    });
}
