using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>加班核对贯通：导入加班申请 → 与系统按打卡算的加班对照 → HR 核对 → 月度汇总按核对结果记。</summary>
public class OvertimeReview_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private const string Code = "2025-12";
    private static readonly DateOnly Monday = new(2025, 12, 1);
    private static readonly DateOnly Tuesday = new(2025, 12, 2);
    private static readonly DateOnly Saturday = new(2025, 12, 6);
    private static readonly Guid Emp = AttendanceTestData.EmployeeAId;

    private readonly IOvertimeReviewAppService _reviews;
    private readonly IPeriodSummaryAppService _summaries;

    public OvertimeReview_Tests()
    {
        _reviews = GetRequiredService<IOvertimeReviewAppService>();
        _summaries = GetRequiredService<IPeriodSummaryAppService>();
    }

    /// <summary>普工计时、周一至六上班、18:00 起算加班、半小时向下取整；周六出勤工时记加班。</summary>
    private async Task SeedAsync()
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-OT", Name = "白班", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5), OvertimeStartTime = TimeSpan.FromHours(18)
        });
        OvertimeRuleDto Rule(DayKindCategory category) => new() { Category = category, Multiplier = 1m, RoundingMinutes = 30, RoundingMode = RoundingMode.Down };
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-OT", Name = "一线", MakeupDeadlineHours = 72, OvertimeEnabled = true,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday } },
            OvertimeRules = { Rule(DayKindCategory.Workday), Rule(DayKindCategory.RestDay), Rule(DayKindCategory.PublicHoliday) }
        });
        await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = Emp, AttendanceGroupId = group.Id, EffectiveDate = Monday });
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { Emp }, From = Monday, To = new DateOnly(2025, 12, 31) });

        // 周期由排班派生，列一次即建出 2025-12
        await GetRequiredService<IPeriodAppService>().GetListAsync(Monday, Monday);
        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () => await employees.UpdateAsync((await employees.GetAsync(Emp)).SetPayType(PayType.GeneralHourly), autoSave: true));
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.CalcSaturdayOvertimePayTypes, SaturdayOvertimePayTypes.Serialize(new[] { PayType.GeneralHourly }));
    }

    private async Task PunchAsync(DateOnly date, params string[] times)
    {
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        var punches = GetRequiredService<IPunchRecordRepository>();
        foreach (var t in times)
            await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, Emp, LocalTime.ToUtc(date, TimeSpan.Parse(t), tz),
                PunchSource.WeCom, PunchKind.Normal, $"{Emp:N}|{date:yyyyMMdd}|{t}", null, null)));
    }

    private async Task<ImportOutcome[]> ImportAsync(params OvertimeRow[] rows)
    {
        var importer = GetRequiredService<OvertimeRequestImporter>();
        return await WithUnitOfWorkAsync(async () =>
        {
            var plan = await importer.PlanAsync(new OvertimeParseResult(rows, Array.Empty<ImportRowError>()), Guid.NewGuid());
            await importer.ApplyAsync(plan);
            return plan.Outcomes.ToArray();
        });
    }

    private static OvertimeRow Request(int rowNo, DateOnly date, string start, string end, int minutes, string name = AttendanceTestData.EmployeeAName)
        => new(rowNo, name, date, TimeSpan.Parse(start), TimeSpan.Parse(end), minutes, "产线员工", null, null);

    private async Task<Dictionary<DateOnly, OvertimeReviewDto>> ListAsync()
        => (await _reviews.GetListAsync(Code, new GetOvertimeReviewsInput { MaxResultCount = 50 })).Items.ToDictionary(x => x.Date);

    private async Task<EmployeePeriodSummaryDto> SummaryAsync() => (await _summaries.GetEmployeeAsync(Code, Emp)).Summary;

    /// <summary>月报读的是落库汇总行，不是个人页的现算。</summary>
    private Task<int> StoredWeekdayOvertimeAsync() => WithUnitOfWorkAsync(async () =>
    {
        var period = await GetRequiredService<PeriodManager>().GetRequiredAsync(Code);
        return (await GetRequiredService<IEmployeePeriodSummaryRepository>().FindAsync(period.Id, Emp))!.Figures.WeekdayOvertimeMinutes;
    });

    [Fact]
    public async Task Requests_are_compared_with_punch_overtime_and_HR_confirmation_drives_the_summary()
    {
        await SeedAsync();
        await PunchAsync(Monday, "08:00", "20:05");
        await PunchAsync(Saturday, "08:00", "17:30");
        // 周一申请 3 小时、打卡只到 20:05；周二申请 2 小时但没有打卡；周六全天申请 8 小时
        await ImportAsync(Request(1, Monday, "18:00", "21:00", 180), Request(2, Tuesday, "18:00", "20:00", 120), Request(3, Saturday, "08:00", "17:30", 480));
        await GetRequiredService<IPeriodAppService>().RecalculateAsync(Code, new RecalculatePeriodInput());

        var rows = await ListAsync();
        (rows[Monday].SystemMinutes, rows[Monday].Comparison, rows[Monday].EffectiveMinutes).ShouldBe((120, OvertimeComparison.Differs, 120));
        (rows[Tuesday].SystemMinutes, rows[Tuesday].Comparison, rows[Tuesday].EffectiveMinutes).ShouldBe((0, OvertimeComparison.Differs, 0));
        (rows[Saturday].SystemMinutes, rows[Saturday].Comparison, rows[Saturday].EffectiveMinutes).ShouldBe((480, OvertimeComparison.Agreed, 480));
        (rows[Monday].Confirmed, rows[Tuesday].Confirmed, rows[Saturday].Confirmed, rows[Saturday].Basis).ShouldBe((false, false, true, null), "一致的不用核对");
        var counts = await _reviews.GetListAsync(Code, new GetOvertimeReviewsInput { MaxResultCount = 1 });
        (counts.PendingDiffersCount, counts.AgreedCount, counts.PendingEmployeeCount).ShouldBe((2, 1, 1), "卡片按人数：一人两天待核对算 1 人");
        rows[Monday].LastPunchLocal!.Value.TimeOfDay.ShouldBe(new TimeSpan(20, 5, 0));
        (rows[Monday].OvertimeStartTime, rows[Monday].OvertimeWholeDay).ShouldBe((TimeSpan.FromHours(18), false));
        rows[Monday].MeasuredMinutes.ShouldBe(125, "实际时长是取整前的分钟，系统加班取整成 120");
        rows[Saturday].OvertimeWholeDay.ShouldBeTrue();

        // 按人分组：按人分页，合计覆盖这个人在筛选下的全部天
        var grouped = await _reviews.GetListAsync(Code, new GetOvertimeReviewsInput { ByEmployee = true, MaxResultCount = 1 });
        (grouped.TotalCount, grouped.Items.Count).ShouldBe((1, 3), "一页一个人，这个人三天都在这一页");
        var group = grouped.Groups!.ShouldHaveSingleItem();
        (group.DayCount, group.RequestedMinutes, group.SystemMinutes, group.EffectiveMinutes, group.PendingCount).ShouldBe((3, 780, 600, 600, 2));

        // 导出与列表同一筛选：只有不一致的两天，申请时长与系统加班按小时
        var export = await _reviews.ExportAsync(Code, new ExportOvertimeReviewsInput { Comparison = OvertimeComparison.Differs });
        var exported = MiniExcel.Query(export.GetStream(), useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
        exported.Select(r => (r["加班日期"], Convert.ToDecimal(r["申请时长(H)"]), Convert.ToDecimal(r["系统加班(H)"]), r["对比"]))
            .ShouldBe(new[] { ((object)Monday.ToString("yyyy-MM-dd"), 3m, 2m, (object)"不一致"), (Tuesday.ToString("yyyy-MM-dd"), 2m, 0m, "不一致") });

        var before = await SummaryAsync();
        (before.WeekdayOvertimeMinutes, before.SaturdayOvertimeMinutes, before.OvertimeMinutes).ShouldBe((120, 480, 600));

        // 按人一次处理：别人的不动；这个人不一致的批量以申请为准，周六单独以系统为准
        (await _reviews.ResolveFilteredAsync(Code, new ResolveFilteredOvertimeReviewsInput { EmployeeId = AttendanceTestData.EmployeeBId, Basis = OvertimeDecisionBasis.Application })).ResolvedCount.ShouldBe(0);
        var batch = await _reviews.ResolveFilteredAsync(Code, new ResolveFilteredOvertimeReviewsInput { EmployeeId = Emp, Comparison = OvertimeComparison.Differs, Basis = OvertimeDecisionBasis.Application });
        batch.ResolvedCount.ShouldBe(2);
        await _reviews.ResolveAsync(Code, new ResolveOvertimeReviewsInput { Days = { new() { EmployeeId = Emp, Date = Saturday } }, Basis = OvertimeDecisionBasis.System });

        var list = await _reviews.GetListAsync(Code, new GetOvertimeReviewsInput { Confirmed = false, MaxResultCount = 50 });
        (list.TotalCount, list.ConfirmedCount).ShouldBe((0, 3));
        var after = await SummaryAsync();
        (after.WeekdayOvertimeMinutes, after.SaturdayOvertimeMinutes, after.OvertimeMinutes).ShouldBe((300, 480, 780));
        (await StoredWeekdayOvertimeAsync()).ShouldBe(300);

        // 撤销周二的核对：回到待核对，先记系统数（0）
        await _reviews.RevokeAsync(Code, new RevokeOvertimeReviewsInput { Days = { new() { EmployeeId = Emp, Date = Tuesday } } });
        (await SummaryAsync()).WeekdayOvertimeMinutes.ShouldBe(180);
        (await StoredWeekdayOvertimeAsync()).ShouldBe(180);
    }

    [Fact]
    public async Task Reimport_with_a_changed_duration_voids_that_days_confirmation()
    {
        await SeedAsync();
        await ImportAsync(Request(1, Monday, "18:00", "20:00", 120), Request(2, Tuesday, "18:00", "20:00", 120));
        await _reviews.ResolveFilteredAsync(Code, new ResolveFilteredOvertimeReviewsInput { Basis = OvertimeDecisionBasis.Application });

        await ImportAsync(Request(1, Monday, "18:00", "21:00", 180), Request(2, Tuesday, "18:00", "20:00", 120));

        var rows = await ListAsync();
        (rows[Monday].Confirmed, rows[Monday].RequestedMinutes).ShouldBe((false, 180));
        rows[Tuesday].Confirmed.ShouldBeTrue("没变的那天决定保留");
    }

    [Fact]
    public async Task One_unknown_name_rejects_the_whole_file()
    {
        await SeedAsync();

        var outcomes = await ImportAsync(Request(1, Monday, "18:00", "20:00", 120), Request(2, Monday, "18:00", "20:00", 120, name: "查无此人"));

        outcomes.ShouldContain(o => o.RowNo == 2 && o.Action == ImportAction.Failed);
        (await ListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Monthly_report_fills_the_overtime_columns_and_the_pivot_sheet()
    {
        await SeedAsync();
        await PunchAsync(Monday, "08:00", "20:05");
        await PunchAsync(Saturday, "08:00", "17:30");
        await ImportAsync(Request(1, Monday, "18:00", "20:00", 120), Request(2, Saturday, "08:00", "17:30", 480));
        var periods = GetRequiredService<IPeriodAppService>();
        await periods.RecalculateAsync(Code, new RecalculatePeriodInput());
        await _reviews.ResolveFilteredAsync(Code, new ResolveFilteredOvertimeReviewsInput { Basis = OvertimeDecisionBasis.Application });
        await periods.SummarizeAsync(Code);

        using var workbook = await WithUnitOfWorkAsync(async () =>
            await GetRequiredService<PeriodExporter>().WriteXlsxAsync(await GetRequiredService<PeriodManager>().GetRequiredAsync(Code)));
        List<IDictionary<string, object>> Sheet(string name) { workbook.Position = 0; return MiniExcel.Query(workbook, useHeaderRow: false, sheetName: name).Cast<IDictionary<string, object>>().ToList(); }

        // 加班汇总表：第 2 行日期、第 3 行星期，第 4 行起每人一行，右侧总计与四个分项
        var pivot = Sheet("加班汇总表");
        pivot[2].Values.Select(v => v?.ToString()).ShouldBe(new[] { "姓名", "星期一", "星期六", null, "周一至周五加班", "周六加班", "周日加班", "周六日加班" });
        pivot[3].Values.Select(v => v?.ToString()).ShouldBe(new[] { AttendanceTestData.EmployeeAName, "2", "8", "10", "2", "8", "0", "8" });
        pivot[4]["A"].ShouldBe("总计");

        // 普工计时表：总加班、周一至周五晚上、周六日全天
        var sheet = Sheet(PeriodExporter.GeneralHourlySheetName);
        var header = sheet.First(r => r.Values.Any(v => v?.ToString() == "总加班时数(H)"));
        string Column(string title) => header.First(kv => kv.Value?.ToString()?.Replace("\n", "") == title).Key;
        var row = sheet.First(r => r.Values.Any(v => v?.ToString() == AttendanceTestData.EmployeeAName));
        (Convert.ToDecimal(row[Column("总加班时数(H)")]), Convert.ToDecimal(row[Column("加班时数（周一至周五晚上）")]), Convert.ToDecimal(row[Column("加班时数（周六日全天）")])).ShouldBe((10m, 2m, 8m));

        // 加班申请明细：HR 的 20 列，申请时长、日期与计入数和加班汇总表一致，核对过的写依据
        var requests = Sheet("加班申请明细");
        requests[0].Values.Count.ShouldBe(20);
        requests.Skip(1).Select(r => (r["A"]?.ToString(), Convert.ToDateTime(r["E"]).Date, Convert.ToDecimal(r["C"]), Convert.ToDecimal(r["L"])))
            .ShouldBe(new[] { (AttendanceTestData.EmployeeAName, Monday.ToDateTime(TimeOnly.MinValue), 2m, 2m), (AttendanceTestData.EmployeeAName, Saturday.ToDateTime(TimeOnly.MinValue), 8m, 8m) });
        requests.Skip(1).Select(r => r["K"]?.ToString()).ShouldAllBe(k => k != null && !k.Contains("待核对"));
    }
}
