using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Timing;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>
/// 2025-12 共 23 个工作日。A（平台组，72 小时补卡时限）：12-01 迟到、12-02 缺下班卡、12-03 缺上班卡，其余 20 天旷工；
/// B（研发中心，未设补卡时限）：12-01、12-04 迟到，其余 21 天旷工。测试时钟 2026-01-15，A 的补卡全部过期。
/// </summary>
public class PeriodIssueExport_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private const string Code = "2025-12";
    private static readonly DateOnly Dec1 = new(2025, 12, 1);

    private static readonly string[] DayHeaders =
    {
        "企微账号", "姓名", "部门", "考勤组", "日期", "星期", "班次", "异常类型", "旷工分钟", "迟到分钟", "早退分钟",
        "最早打卡", "最晚打卡", "补卡截止", "补卡状态", "复核状态", "审批中单据"
    };

    private readonly IPeriodExportAppService _export;
    private readonly IPeriodAppService _periods;

    public PeriodIssueExport_Tests()
    {
        _export = GetRequiredService<IPeriodExportAppService>();
        _periods = GetRequiredService<IPeriodAppService>();
    }

    private async Task<Guid> AssignGroupAsync(Guid employeeId, string name, int? makeupDeadlineHours)
    {
        var shift = await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "早班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var group = await GetRequiredService<IAttendanceGroupAppService>().CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = name, MakeupDeadlineHours = makeupDeadlineHours,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
        await GetRequiredService<IEmployeeAssignmentAppService>().CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = employeeId, AttendanceGroupId = group.Id, EffectiveDate = Dec1 });
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { employeeId }, From = Dec1, To = Dec1 });
        return group.Id;
    }

    /// <summary>UTC = 本地 − 8h（Asia/Shanghai）。</summary>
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

    private async Task<(Guid GroupA, Guid GroupB)> SeedAsync(Func<Task>? beforeRecalculate = null)
    {
        var groupA = await AssignGroupAsync(AttendanceTestData.EmployeeAId, "白班组", 72);
        var groupB = await AssignGroupAsync(AttendanceTestData.EmployeeBId, "夜班组", null);
        await PunchAsync(AttendanceTestData.EmployeeAId, Dec1, "09:00", "17:30");
        await PunchAsync(AttendanceTestData.EmployeeAId, Dec1.AddDays(1), "08:00");
        await PunchAsync(AttendanceTestData.EmployeeAId, Dec1.AddDays(2), "17:30");
        await PunchAsync(AttendanceTestData.EmployeeBId, Dec1, "09:00", "17:30");
        await PunchAsync(AttendanceTestData.EmployeeBId, Dec1.AddDays(3), "08:30", "17:30");
        if (beforeRecalculate != null) await beforeRecalculate();
        await _periods.RecalculateAsync(Code, new RecalculatePeriodInput());
        return (groupA, groupB);
    }

    private async Task InsertCorrectionAsync(Guid employeeId, DateOnly date, CorrectionPayload payload)
    {
        var correction = new AttendanceCorrection(Guid.NewGuid(), null, employeeId, date, date, payload, "已与部门确认");
        await WithUnitOfWorkAsync(() => GetRequiredService<ICorrectionRepository>().InsertAsync(correction, autoSave: true));
    }

    private sealed record Workbook(IRemoteStreamContent File, List<string> SheetNames, Dictionary<string, List<IDictionary<string, object?>>> Sheets, Dictionary<string, List<object?>> Headers)
    {
        public List<IDictionary<string, object?>> Days => Sheets["逐日明细"];
        public List<IDictionary<string, object?>> ByType => Sheets["按类型"];

        public IDictionary<string, object?> Day(string name, DateOnly date) => Days.Single(r => (string?)r["姓名"] == name && (string?)r["日期"] == date.ToString("yyyy-MM-dd"));

        /// <summary>概况页的一行，按「项目」列找。</summary>
        public IDictionary<string, object?> Overview(string item) => Sheets["概况"].Single(r => (string?)r["项目"] == item);
    }

    private async Task<Workbook> ExportAsync(GetIssueExportInput? input = null)
    {
        var file = await _export.ExportIssuesAsync(Code, input ?? new GetIssueExportInput());
        using var ms = new MemoryStream();
        await file.GetStream().CopyToAsync(ms);
        ms.Position = 0;
        var names = MiniExcel.GetSheetNames(ms);
        var sheets = new Dictionary<string, List<IDictionary<string, object?>>>();
        var headers = new Dictionary<string, List<object?>>();
        foreach (var name in names)
        {
            ms.Position = 0;
            sheets[name] = MiniExcel.Query(ms, useHeaderRow: true, sheetName: name).Cast<IDictionary<string, object?>>().ToList();
            ms.Position = 0;
            headers[name] = MiniExcel.Query(ms, useHeaderRow: false, sheetName: name).Cast<IDictionary<string, object?>>().First().Values.ToList();
        }
        return new Workbook(file, names, sheets, headers);
    }

    private static int Number(object? cell) => Convert.ToInt32(cell);

    [Fact]
    public async Task Overview_reports_the_latest_successful_period_sync()
    {
        await SeedAsync();
        (await ExportAsync()).Overview("企微全量同步")["内容"].ShouldBe("没有同步过");
        var done = SyncRun.CreateQueued(Guid.NewGuid(), null, Code, null, new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc));
        done.Start(new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc));
        done.SetPeriodCounts(3, 4);
        done.CompleteWeCom(new DateTime(2025, 12, 20, 0, 5, 0, DateTimeKind.Utc), new WeComSyncCounts(0, 0, 0, 0, 0, 0, 0, 0, 0));
        var failed = SyncRun.CreateQueued(Guid.NewGuid(), null, Code, null, new DateTime(2025, 12, 21, 0, 0, 0, DateTimeKind.Utc));
        failed.Fail(new DateTime(2025, 12, 21, 0, 1, 0, DateTimeKind.Utc), "boom");
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<ISyncRunRepository>().InsertAsync(done);
            await GetRequiredService<ISyncRunRepository>().InsertAsync(failed);
        });

        var content = (string?)(await ExportAsync()).Overview("企微全量同步")["内容"];

        content.ShouldNotBeNull();
        content.ShouldEndWith("覆盖 3 人");
        content.ShouldContain("2025-12-20");
    }

    [Fact]
    public async Task Writes_Four_Sheets_With_One_Day_Row_Per_Issue_Day_And_Filters_Like_The_Issue_List()
    {
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        await SeedAsync(async () =>
        {
            var pendingLeave = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "SP-PENDING", null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, new DateOnly(2025, 12, 9), new DateOnly(2025, 12, 10), DayPart.Morning, DayPart.Afternoon, null, null, "2天", 2, DurationUnit.Days);
            pendingLeave.SetStatus(ImportedRequestStatus.Pending);
            var rejectedLeave = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "SP-REJECTED", null)
                .SetDetails(LeaveType.Sick, null, RequestGranularity.HalfDay, new DateOnly(2025, 12, 15), new DateOnly(2025, 12, 15), DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1, DurationUnit.Days);
            rejectedLeave.SetStatus(ImportedRequestStatus.Rejected);
            var day = new DateOnly(2025, 12, 10);
            var pendingMakeup = new MakeupRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "MK-PENDING", null)
                .SetDetails(day, PunchType.CheckIn, "上班-未打卡", LocalTime.ToUtc(day.ToDateTime(new TimeOnly(8, 0)), tz));
            pendingMakeup.SetStatus(ImportedRequestStatus.Pending);
            await WithUnitOfWorkAsync(async () =>
            {
                await GetRequiredService<ILeaveRequestRepository>().InsertAsync(pendingLeave);
                await GetRequiredService<ILeaveRequestRepository>().InsertAsync(rejectedLeave);
                await GetRequiredService<IMakeupRequestRepository>().InsertAsync(pendingMakeup);
            });
        });

        var book = await ExportAsync();

        book.File.FileName.ShouldMatch(@"^attendance-issues-2025-12-draft-\d{12}\.xlsx$");
        book.File.ContentType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        book.SheetNames.ShouldBe(new[] { "概况", "按类型", "逐日明细", "说明" });
        book.Headers["逐日明细"].ShouldBe(DayHeaders);
        book.Days.Count.ShouldBe(46);
        // 部门「研发中心」排在「研发中心/平台组」前；同一人按日期
        book.Days.Take(23).ShouldAllBe(r => (string?)r["姓名"] == AttendanceTestData.EmployeeBName);
        book.Days.Select(r => (string?)r["日期"]).Take(23).ShouldBeInOrder();
        // 文件离开系统后只认得企微账号与姓名，内部 Id 不该出现
        var guid = new Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        book.Sheets.Values.SelectMany(rows => rows).SelectMany(r => r.Values).ShouldAllBe(v => v == null || !guid.IsMatch(v.ToString()!));

        // 逐日行用网页上的异常名，带班次、组与打卡
        var late = book.Day(AttendanceTestData.EmployeeAName, Dec1);
        late["企微账号"].ShouldBe(AttendanceTestData.EmployeeAWeComId);
        late["部门"].ShouldBe("研发中心/平台组");
        late["考勤组"].ShouldBe("白班组");
        late["班次"].ShouldBe("早班");
        late["星期"].ShouldBe("周一");
        late["异常类型"].ShouldBe("迟到");
        Number(late["迟到分钟"]).ShouldBe(60);
        late["最早打卡"].ShouldBe("09:00");
        late["最晚打卡"].ShouldBe("17:30");
        late["补卡状态"].ShouldBe("已过期");
        late["复核状态"].ShouldBe("未复核");
        ((string?)late["补卡截止"]).ShouldNotBeNullOrEmpty();
        book.Day(AttendanceTestData.EmployeeAName, Dec1.AddDays(1))["异常类型"].ShouldBe("缺下班卡");
        book.Day(AttendanceTestData.EmployeeAName, Dec1.AddDays(2))["异常类型"].ShouldBe("缺上班卡");
        var absent = book.Day(AttendanceTestData.EmployeeAName, Dec1.AddDays(4));
        absent["异常类型"].ShouldBe("旷工");
        absent["最早打卡"].ShouldBeNull();

        // 没设补卡时限的组写明白，不写 9999 年
        book.Day(AttendanceTestData.EmployeeBName, Dec1)["补卡截止"].ShouldBe("未设，一直可补");
        book.Days.ShouldAllBe(r => !(r["补卡截止"] ?? "").ToString()!.Contains("9999"));
        Number(book.Overview("已过期")["天数"]).ShouldBe(23);
        Number(book.Overview("未设时限")["天数"]).ShouldBe(23);
        Number(book.Overview("未设时限")["人数"]).ShouldBe(1);

        // 只列审批中的单据，驳回的不算
        book.Day(AttendanceTestData.EmployeeAName, new DateOnly(2025, 12, 9))["审批中单据"].ShouldBe("请假");
        book.Day(AttendanceTestData.EmployeeAName, new DateOnly(2025, 12, 10))["审批中单据"].ShouldBe("请假、补卡");
        book.Day(AttendanceTestData.EmployeeAName, new DateOnly(2025, 12, 15))["审批中单据"].ShouldBeNull();
        book.Day(AttendanceTestData.EmployeeBName, new DateOnly(2025, 12, 9))["审批中单据"].ShouldBeNull();

        // 补卡状态筛选与清单同口径：已过期只剩 A
        var expired = await ExportAsync(new GetIssueExportInput { Status = IssueStatus.Expired });
        expired.Days.Count.ShouldBe(23);
        expired.Days.ShouldAllBe(r => (string?)r["姓名"] == AttendanceTestData.EmployeeAName);

        // 日期在周期内收窄，越出周期的一端按周期边界
        var firstWeek = await ExportAsync(new GetIssueExportInput { From = new DateOnly(2025, 11, 20), To = new DateOnly(2025, 12, 5) });
        firstWeek.Days.Select(r => (string?)r["日期"]).Distinct().Order().ShouldBe(new[] { "2025-12-01", "2025-12-02", "2025-12-03", "2025-12-04", "2025-12-05" });
        firstWeek.Days.Count.ShouldBe(10);
        firstWeek.Overview("筛选")["内容"]!.ToString()!.ShouldContain("2025-11-20 至 2025-12-05");

        // 部门筛选与异常清单同口径
        var issues = GetRequiredService<IIssueAppService>();
        async Task<(int Exported, long Listed)> CountAsync(Guid departmentId, bool includeSub)
        {
            var filtered = await ExportAsync(new GetIssueExportInput { DepartmentId = departmentId, IncludeSubDepartments = includeSub });
            var listed = await issues.GetListAsync(new GetIssueListInput { From = Dec1, To = new DateOnly(2025, 12, 31), DepartmentId = departmentId, IncludeSubDepartments = includeSub, MaxResultCount = 1 });
            return (filtered.Days.Count, listed.TotalCount);
        }
        (await CountAsync(AttendanceTestData.DepartmentRootId, true)).ShouldBe((46, 46L));
        (await CountAsync(AttendanceTestData.DepartmentRootId, false)).ShouldBe((23, 23L));
        (await CountAsync(AttendanceTestData.DepartmentChildId, true)).ShouldBe((23, 23L));
        var child = await ExportAsync(new GetIssueExportInput { DepartmentId = AttendanceTestData.DepartmentChildId });
        child.Days.ShouldAllBe(r => (string?)r["部门"] == "研发中心/平台组");
        child.Overview("筛选")["内容"]!.ToString()!.ShouldContain("研发中心/平台组（含下级）");
        var bothDepartments = await ExportAsync(new GetIssueExportInput { DepartmentIds = { AttendanceTestData.DepartmentChildId, AttendanceTestData.DepartmentRootId }, IncludeSubDepartments = false });
        bothDepartments.Days.Count.ShouldBe(46);
        bothDepartments.Overview("筛选")["内容"]!.ToString()!.ShouldContain("研发中心/平台组、研发中心（不含下级）");

        // 两种类型：按类型页每人每类一行
        var twoTypes = await ExportAsync(new GetIssueExportInput { IssueTypes = { AttendanceIssueFlags.Late, AttendanceIssueFlags.MissingCheckOut } });
        twoTypes.Headers["按类型"].ShouldBe(new object?[] { "类型", "企微账号", "姓名", "部门", "考勤组", "天数", "其中未复核" });
        twoTypes.ByType.Select(r => ((string?)r["类型"], (string?)r["姓名"], Number(r["天数"]))).ShouldBe(new[]
        {
            ("缺下班卡", AttendanceTestData.EmployeeAName, 1),
            ("迟到", AttendanceTestData.EmployeeBName, 2),
            ("迟到", AttendanceTestData.EmployeeAName, 1)
        });
        twoTypes.ByType.Single(r => (string?)r["类型"] == "迟到" && (string?)r["姓名"] == AttendanceTestData.EmployeeBName)["考勤组"].ShouldBe("夜班组");
        twoTypes.Days.Count.ShouldBe(4);
        Number(twoTypes.Overview("有异常")["人数"]).ShouldBe(2);
        Number(twoTypes.Overview("有异常")["天数"]).ShouldBe(4);
        Number(twoTypes.Overview("迟到")["天数"]).ShouldBe(3);
        Number(twoTypes.Overview("旷工")["天数"]).ShouldBe(0);
    }

    [Fact]
    public async Task Unreviewed_Filter_Keeps_Only_Unreviewed_Days_And_Review_Column_Names_The_Kind()
    {
        await SeedAsync();
        await InsertCorrectionAsync(AttendanceTestData.EmployeeAId, Dec1, new ConfirmPayload(AttendanceIssueFlags.Late, 60, 0, 0));
        await InsertCorrectionAsync(AttendanceTestData.EmployeeAId, Dec1.AddDays(4), new ExcuseDayPayload(AttendanceIssueFlags.Absent));

        var all = await ExportAsync();
        all.Day(AttendanceTestData.EmployeeAName, Dec1)["复核状态"].ShouldBe("确认无误");
        all.Day(AttendanceTestData.EmployeeAName, Dec1.AddDays(4))["复核状态"].ShouldBe("已纠正");
        all.Days.Count(r => (string?)r["复核状态"] == "未复核").ShouldBe(44);
        Number(all.Overview("未复核")["天数"]).ShouldBe(44);
        Number(all.Overview("已纠正")["天数"]).ShouldBe(1);
        Number(all.Overview("确认无误")["天数"]).ShouldBe(1);

        var unreviewed = await ExportAsync(new GetIssueExportInput { Reviewed = false });
        unreviewed.Days.Count.ShouldBe(44);
        unreviewed.Days.ShouldAllBe(r => (string?)r["复核状态"] == "未复核");
        unreviewed.Days.ShouldNotContain(r => (string?)r["姓名"] == AttendanceTestData.EmployeeAName && (string?)r["日期"] == "2025-12-01");
    }

    [Fact]
    public async Task No_Issue_In_Range_Still_Writes_Every_Sheet_With_Zero_Overview()
    {
        await AssignGroupAsync(AttendanceTestData.EmployeeAId, "白班组", 72);
        await GetRequiredService<PeriodManager>().EnsurePeriodsAsync();

        var book = await ExportAsync();

        book.SheetNames.ShouldBe(new[] { "概况", "按类型", "逐日明细", "说明" });
        book.Days.ShouldBeEmpty();
        book.ByType.ShouldBeEmpty();
        book.Headers["逐日明细"].ShouldBe(DayHeaders);
        book.Headers["按类型"].First().ShouldBe("类型");
        Number(book.Overview("有异常")["人数"]).ShouldBe(0);
        Number(book.Overview("有异常")["天数"]).ShouldBe(0);
    }
}
