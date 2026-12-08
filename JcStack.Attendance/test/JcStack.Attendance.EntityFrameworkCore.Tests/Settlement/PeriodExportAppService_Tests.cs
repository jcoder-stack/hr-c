using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.Content;
using Volo.Abp.SettingManagement;
using Volo.Abp.Validation;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class PeriodExportAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IPeriodAppService _periods;
    private readonly IPeriodExportAppService _export;
    private readonly PeriodExporter Exporter;

    public PeriodExportAppService_Tests()
    {
        _periods = GetRequiredService<IPeriodAppService>();
        _export = GetRequiredService<IPeriodExportAppService>();
        Exporter = GetRequiredService<PeriodExporter>();
    }

    private async Task<AttendanceGroupDto> CreateGroupAsync(string name)
    {
        var shifts = GetRequiredService<IShiftAppService>(); var groups = GetRequiredService<IAttendanceGroupAppService>();
        var shift = await shifts.CreateAsync(new CreateUpdateShiftDto { Code = "S-" + Guid.NewGuid().ToString("N")[..6], Name = "S", Type = ShiftType.Fixed, Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } }, LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5) });
        return await groups.CreateAsync(new CreateUpdateAttendanceGroupDto
        {
            Code = "G-" + Guid.NewGuid().ToString("N")[..6], Name = name, MakeupDeadlineHours = 72,
            WorkPattern = new WorkPatternDto { Type = WorkPatternType.Weekly, ShiftId = shift.Id, RestDays = { DayOfWeek.Sunday, DayOfWeek.Saturday } },
            OvertimeRules = { new() { Category = DayKindCategory.Workday, Multiplier = 1m }, new() { Category = DayKindCategory.RestDay, Multiplier = 1m }, new() { Category = DayKindCategory.PublicHoliday, Multiplier = 1m } }
        });
    }

    protected async Task<Guid> SeedGroupAsync(Guid employeeId, DateOnly effective, bool activeGroup = true, DateOnly? expiry = null)
    {
        var groups = GetRequiredService<IAttendanceGroupAppService>(); var assignments = GetRequiredService<IEmployeeAssignmentAppService>();
        var group = await CreateGroupAsync("G");
        if (!activeGroup) await groups.DeactivateAsync(group.Id);
        await assignments.CreateAsync(new CreateEmployeeAssignmentDto { EmployeeId = employeeId, AttendanceGroupId = group.Id, EffectiveDate = effective, ExpiryDate = expiry });
        // 分配创建不会自动排班；这里先落一天排班，使 EnsurePeriodsAsync 能在重算前就发现该周期
        await GetRequiredService<IScheduleAppService>().GenerateAsync(new GenerateScheduleInput { EmployeeIds = { employeeId }, From = effective, To = effective });
        return group.Id;
    }

    /// <summary>休息日被覆盖成工作日却不指定班次：生成器逐日解析会抛 010203，巡检据此报 ScheduleBlocked。</summary>
    private async Task<AttendancePeriod> SeedPeriodWithAScheduleBlockedIssueAsync()
    {
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var overrides = GetRequiredService<IScheduleOverrideRepository>();
        // Dec 7 是周日，种子组的周休日
        await WithUnitOfWorkAsync(() => overrides.InsertAsync(new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.AttendanceGroup, groupId, new DateOnly(2025, 12, 7), ScheduleOverrideKind.ScheduledWorkday, null, null)));
        var manager = GetRequiredService<PeriodManager>();
        await manager.EnsurePeriodsAsync();
        return await manager.GetRequiredAsync("2025-12");
    }

    private async Task SeedHrDatesAsync(Guid employeeId, DateOnly hireDate, DateOnly leaveDate)
    {
        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var employee = await employees.GetAsync(employeeId);
            employee.CorrectHireDate(hireDate).Terminate(leaveDate);
            await employees.UpdateAsync(employee);
        });
    }

    /// <summary>UTC = 本地 − 8h（Asia/Shanghai）。</summary>
    private async Task PunchAsync(Guid employeeId, DateOnly date, params string[] times)
    {
        var punches = GetRequiredService<IPunchRecordRepository>();
        foreach (var time in times)
        {
            var parts = time.Split(':');
            var localMinutes = int.Parse(parts[0]) * 60 + int.Parse(parts[1]);
            var utc = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(localMinutes - 8 * 60);
            await WithUnitOfWorkAsync(() => punches.InsertAsync(new PunchRecord(Guid.NewGuid(), null, employeeId, utc, PunchSource.WeCom, PunchKind.Normal, $"{employeeId:N}|{date:yyyy-MM-dd}|{time}", null, null)));
        }
    }

    [Fact]
    public async Task Should_Export_Xlsx_Sheets_Csv_Summary_And_Issue_Lists()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await SeedHrDatesAsync(AttendanceTestData.EmployeeAId, new DateOnly(2020, 3, 2), new DateOnly(2026, 6, 30));
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:00", "17:30");
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        var xlsx = await _export.ExportAsync("2025-12", new GetPeriodExportInput());
        // 未封账的文件也会被转发：文件名要看得出是草稿以及导出时刻
        xlsx.FileName.ShouldMatch(@"^attendance-2025-12-draft-\d{12}\.xlsx$"); xlsx.ContentType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        using var ms = new MemoryStream(); await xlsx.GetStream().CopyToAsync(ms); ms.Position = 0;
        MiniExcel.GetSheetNames(ms).ShouldBe(new[] { "月薪考勤统计", "普工计时考勤统计", "计时考勤统计", "产品B计件（含支援）考勤", "迟到早退补卡", "加班汇总表", "加班申请明细", "月度汇总", "逐日明细", "人工纠正", "说明" });
        var summary = MiniExcel.Query(ms, useHeaderRow: true, sheetName: "月度汇总").Cast<IDictionary<string, object>>().ToList();
        summary.Count.ShouldBe(1); summary[0]["应出勤天"].ToString().ShouldBe("23");
        // 数字要落成数值单元格，HR 才能在 Excel 里直接求和
        summary[0]["应出勤天"].ShouldBeOfType<double>(); summary[0]["实际出勤天"].ShouldBeOfType<double>(); summary[0].Keys.First().ShouldBe("企微账号"); summary[0]["企微账号"].ShouldBe(AttendanceTestData.EmployeeAWeComId);
        // HR 用入职 / 离职日核对当月该不该有考勤；写成日期单元格而非文本，Excel 里才排得了序
        DateOnly.FromDateTime((DateTime)summary[0]["入职日期"]).ShouldBe(new DateOnly(2020, 3, 2));
        DateOnly.FromDateTime((DateTime)summary[0]["离职日期"]).ShouldBe(new DateOnly(2026, 6, 30));
        summary[0]["在职状态"].ToString().ShouldBe("离职");   // 有离职日期就是离职状态，两者不再各写各的
        ms.Position = 0;

        // HR 版式：标题、分组表头、列名三行之后才是数据，HR 整块复制出去用；这个人没有不在职或未核算的天，验证列（各列之和）等于应出勤。
        // 这张表按模板出、再并进工作簿，要带着它自己的单元格样式
        var hr = MiniExcel.Query(ms, useHeaderRow: false, sheetName: "月薪考勤统计").Cast<IDictionary<string, object>>().ToList();
        ms.Position = 0;
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
        using (var styles = new StreamReader(zip.GetEntry("xl/styles.xml")!.Open()))
            (await styles.ReadToEndAsync()).ShouldContain("宋体");
        ms.Position = 0;
        hr.Count.ShouldBe(4);
        hr[0]["A"].ShouldBe("2025年12月薪员工考勤汇总表"); hr[1]["A"].ShouldBe("部门人员"); hr[1]["J"].ShouldBe("出勤");
        hr[2]["R"].ShouldBe("总出勤天数"); hr[2]["W"].ShouldBe("验证列");
        hr[3]["B"].ShouldBe(AttendanceTestData.EmployeeAName); Convert.ToDecimal(hr[3]["J"]).ShouldBe(23m); Convert.ToDecimal(hr[3]["W"]).ShouldBe(23m);
        // 入职时间要是日期单元格（数值 + 日期格式），不能是文本
        var hired = hr[3]["H"] is DateTime date ? date : DateTime.FromOADate(Convert.ToDouble(hr[3]["H"]));
        hr[3]["H"].ShouldNotBeOfType<string>(); DateOnly.FromDateTime(hired).ShouldBe(new DateOnly(2020, 3, 2));

        // 迟到早退补卡：分组表头、列名两行之后是数据。23 个工作日只有 12/1 打了卡，其余 22 天各记一次旷工；
        // 没有的写「--」（补卡申请、缺卡未补、缺卡共计也是），HR 自己填的列留空
        var anomaly = MiniExcel.Query(ms, useHeaderRow: false, sheetName: "迟到早退补卡").Cast<IDictionary<string, object>>().ToList();
        ms.Position = 0;
        anomaly.Count.ShouldBe(3);
        anomaly[0]["B"].ShouldBe("所属规则"); anomaly[0]["C"].ShouldBe("异常统计"); anomaly[0]["L"].ShouldBe("补卡申请"); anomaly[0]["V"].ShouldBe("事假/旷工天数");
        anomaly[1]["H"].ToString()!.ShouldStartWith("旷工次数");
        anomaly[2]["A"].ShouldBe(AttendanceTestData.EmployeeAName); Convert.ToInt32(anomaly[2]["H"]).ShouldBe(22); Convert.ToInt32(anomaly[2]["C"]).ShouldBe(22);
        anomaly[2]["H"].ShouldNotBeOfType<string>(); anomaly[2]["D"].ShouldBe("--");
        anomaly[2]["L"].ShouldBe("--"); anomaly[2]["M"].ShouldBe("--"); anomaly[2]["N"].ShouldBe("--"); anomaly[2]["O"].ShouldBeNull();

        var days = MiniExcel.Query(ms, useHeaderRow: true, sheetName: "逐日明细").Cast<IDictionary<string, object>>().ToList();
        days.Count.ShouldBe(31); days.Single(d => d["日期"].ToString() == "2025-12-01")["段1进"].ToString().ShouldBe("08:00");
        ms.Position = 0;
        var notes = MiniExcel.Query(ms, useHeaderRow: true, sheetName: "说明").Cast<IDictionary<string, object>>().ToDictionary(r => r["项目"]?.ToString() ?? "", r => r["内容"]?.ToString());
        notes["状态"]!.ShouldStartWith("未封账"); notes["导出范围"].ShouldBe("全部员工"); notes["人数"].ShouldBe("1"); days.Single(d => d["日期"].ToString() == "2025-12-02")["异常"].ToString()!.ShouldContain("旷工");

        var csv = await _export.ExportAsync("2025-12", new GetPeriodExportInput { Format = "csv" });
        csv.FileName.ShouldMatch(@"^attendance-2025-12-draft-\d{12}\.csv$"); csv.ContentType.ShouldBe("text/csv");
        using var reader = new StreamReader(csv.GetStream(), System.Text.Encoding.UTF8);
        var lines = (await reader.ReadToEndAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines[0].ShouldStartWith("企微账号,姓名,部门,考勤组,入职日期,离职日期,在职状态,核算方式,计薪方式,应出勤天"); lines.Length.ShouldBe(2);

        var issues = await _export.ExportIssuesAsync("2025-12", new GetIssueExportInput());
        using var im = new MemoryStream(); await issues.GetStream().CopyToAsync(im); im.Position = 0;
        MiniExcel.Query(im, useHeaderRow: true, sheetName: "逐日明细").Count().ShouldBe(22);

        var setup = await _export.ExportSetupIssuesAsync("2025-12");
        setup.FileName.ShouldBe("attendance-setup-issues-2025-12.csv");
        await Should.ThrowAsync<AbpValidationException>(() => _export.ExportAsync("2025-12", new GetPeriodExportInput { Format = "pdf" }));
    }

    [Fact]
    public async Task Setup_Issue_Export_Shows_The_Observed_Rule_And_The_Assigned_Group()
    {
        // 规则不一致的行要带上企微看到的规则与系统分到的组，HR 才判断得了该改哪一边
        var period = await SeedPeriodWithAScheduleBlockedIssueAsync();
        var observed = await CreateGroupAsync("夜班组");
        await WithUnitOfWorkAsync(() => GetRequiredService<IRuleGroupMappingRepository>().InsertAsync(
            new RuleGroupMapping(Guid.NewGuid(), null, observed.Name, observed.Id, new DateOnly(2025, 1, 1), null)));
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRuleSpanRepository>().InsertAsync(new EmployeeRuleSpan(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, observed.Name,
            new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31))));

        var (headers, rows) = await Exporter.BuildSetupIssueRowsAsync(period);

        var mismatch = rows.Single(r => (string?)r[0] == "企微规则与分配不一致");
        mismatch[headers.IndexOf("观测规则名")].ShouldBe("夜班组");
        mismatch[headers.IndexOf("当前分配组")].ShouldBe("G");
    }

    [Fact]
    public async Task Day_Detail_Export_Keeps_Every_Row_With_Its_Own_Employee()
    {
        // 两人的排班区间长度不同：逐日明细一次性预取全员数据后再分组，分错人会立刻表现为行数或日期区间对不上
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 11));
        var schedules = GetRequiredService<IScheduleAppService>();
        await schedules.GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeAId }, From = new DateOnly(2025, 12, 1), To = new DateOnly(2025, 12, 31) });
        await schedules.GenerateAsync(new GenerateScheduleInput { EmployeeIds = { AttendanceTestData.EmployeeBId }, From = new DateOnly(2025, 12, 11), To = new DateOnly(2025, 12, 31) });
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:00", "17:30");
        await PunchAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 11), "08:00", "17:30");
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");
        var period = await GetRequiredService<PeriodManager>().GetRequiredAsync("2025-12");

        var rows = await Exporter.BuildDayRowsAsync(period);

        var byEmployee = rows.GroupBy(r => (string?)r["姓名"]).ToDictionary(g => g.Key!, g => g.Select(r => (string?)r["日期"]).ToList());
        rows.Count.ShouldBe(31 + 21);
        byEmployee[AttendanceTestData.EmployeeAName].Count.ShouldBe(31);
        byEmployee[AttendanceTestData.EmployeeBName].Count.ShouldBe(21);
        byEmployee[AttendanceTestData.EmployeeBName].Min().ShouldBe("2025-12-11");
        rows.Single(r => (string?)r["姓名"] == AttendanceTestData.EmployeeAName && (string?)r["日期"] == "2025-12-01")["段1进"].ShouldBe("08:00");
        rows.Single(r => (string?)r["姓名"] == AttendanceTestData.EmployeeBName && (string?)r["日期"] == "2025-12-11")["段1进"].ShouldBe("08:00");
    }

    private static readonly string[] SummaryHeaderOrder =
    {
        "企微账号", "姓名", "部门", "考勤组", "入职日期", "离职日期", "在职状态", "核算方式", "计薪方式", "应出勤天", "已核算天", "实际出勤天", "加班时长(小时)", "总出勤天", "应出勤(周一至五)", "实际出勤(周一至五)", "总出勤(周一至五)", "法定假期(天)", "不在职(天)", "调班差异(天)", "调休算出勤(天)", "班次不符待处理(天)", "没排班有打卡(天)", "旷工天", "旷工分钟", "请假天",
        "病假天", "年假天", "事假天", "产假天", "陪产假天", "丧假天", "婚假天", "工伤天", "调休天", "公司年假天", "其他假天", "请假时长(小时)",
        "外出天", "出差天", "迟到次数", "迟到分钟", "早退次数", "早退分钟", "缺进卡次数", "缺出卡次数", "补卡次数", "异常天数", "总工时(小时)", "人工纠正(次)"
    };

    private async Task<List<string>> ExportedEmployeeNamesAsync(GetPeriodExportInput input)
    {
        input.Format = "csv";
        var csv = await _export.ExportAsync("2025-12", input);
        using var reader = new StreamReader(csv.GetStream(), System.Text.Encoding.UTF8);
        return (await reader.ReadToEndAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.Split(',')[1]).ToList();
    }

    [Fact]
    public async Task Export_Keeps_Only_The_Employees_Inside_The_Departments_And_The_Attendance_Group()
    {
        // A 在「平台组」（研发中心的子部门），B 直属「研发中心」，两人各自一个考勤组
        var groupA = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var groupB = await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput())).Count.ShouldBe(2);
        // 多选考勤组取并集，再与部门取交集
        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput { AttendanceGroupIds = { groupA, groupB } })).Count.ShouldBe(2);
        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput { DepartmentIds = { AttendanceTestData.DepartmentChildId }, IncludeSubDepartments = false, AttendanceGroupIds = { groupA, groupB } }))
            .ShouldBe(new[] { AttendanceTestData.EmployeeAName });
        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput { DepartmentIds = { AttendanceTestData.DepartmentChildId }, IncludeSubDepartments = false }))
            .ShouldBe(new[] { AttendanceTestData.EmployeeAName });
        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput { AttendanceGroupId = groupB }))
            .ShouldBe(new[] { AttendanceTestData.EmployeeBName });
        // 部门与考勤组同时给出时取交集：A 的部门 ∩ B 的组为空
        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput { DepartmentIds = { AttendanceTestData.DepartmentChildId }, IncludeSubDepartments = false, AttendanceGroupId = groupB }))
            .ShouldBeEmpty();
        // 个人考勤页的单人导出：只留这个人，与部门筛选同样取交集
        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput { EmployeeId = AttendanceTestData.EmployeeBId }))
            .ShouldBe(new[] { AttendanceTestData.EmployeeBName });
        (await ExportedEmployeeNamesAsync(new GetPeriodExportInput { DepartmentIds = { AttendanceTestData.DepartmentChildId }, IncludeSubDepartments = false, EmployeeId = AttendanceTestData.EmployeeBId }))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task Summary_And_Day_Rows_Carry_Makeup_Count_And_Leave_Hours()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        var leaveDay = new DateOnly(2025, 12, 2); var makeupDay = new DateOnly(2025, 12, 3);
        DateTime Local(DateOnly d, string t) => LocalTime.ToUtc(d.ToDateTime(TimeOnly.Parse(t)), tz);
        await WithUnitOfWorkAsync(async () =>
        {
            await GetRequiredService<ILeaveRequestRepository>().InsertAsync(
                new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "WC-HOURLY", null)
                    .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, leaveDay, leaveDay, null, null, Local(leaveDay, "14:00"), Local(leaveDay, "15:00"), "1小时", 1m, DurationUnit.Hours));
            await GetRequiredService<IMakeupRequestRepository>().InsertAsync(
                new MakeupRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "MK-x", null).SetDetails(makeupDay, PunchType.CheckIn, "上班-未打卡", Local(makeupDay, "08:00")));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");
        var period = await GetRequiredService<PeriodManager>().GetRequiredAsync("2025-12");

        var (headers, rows) = await WithUnitOfWorkAsync(() => Exporter.BuildSummaryRowsAsync(period));
        var row = rows.Single();
        Convert.ToInt32(row[headers.IndexOf("补卡次数")]).ShouldBe(1);
        Convert.ToDecimal(row[headers.IndexOf("请假时长(小时)")]).ShouldBe(1.00m);

        var dayRows = await Exporter.BuildDayRowsAsync(period);
        Convert.ToInt32(dayRows.Single(r => (string?)r["日期"] == "2025-12-03")["补卡次数"]).ShouldBe(1);
        Convert.ToInt32(dayRows.Single(r => (string?)r["日期"] == "2025-12-02")["补卡次数"]).ShouldBe(0);
    }

    [Fact]
    public async Task Manual_Settlement_Group_Exports_One_Row_Marked_Manual_With_Blank_Numbers()
    {
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:00", "17:30");
        // 走应用服务改核算方式，顺带证明 DTO ↔ 实体的映射接上了
        var groups = GetRequiredService<IAttendanceGroupAppService>();
        var dto = await groups.GetAsync(groupId);
        await groups.UpdateAsync(groupId, new CreateUpdateAttendanceGroupDto
        {
            Code = dto.Code, Name = dto.Name, WorkPattern = dto.WorkPattern, HolidayCalendarCode = dto.HolidayCalendarCode,
            MakeupDeadlineHours = dto.MakeupDeadlineHours, GenerateIssues = dto.GenerateIssues, OvertimeRules = dto.OvertimeRules,
            SettlementMode = SettlementMode.Manual
        });
        (await groups.GetAsync(groupId)).SettlementMode.ShouldBe(SettlementMode.Manual);
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        var csv = await _export.ExportAsync("2025-12", new GetPeriodExportInput { Format = "csv" });
        using var reader = new StreamReader(csv.GetStream(), System.Text.Encoding.UTF8);
        var lines = (await reader.ReadToEndAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(2);
        var cells = lines[1].Split(',');
        cells[6].ShouldBe("在职"); cells[7].ShouldBe("人工"); cells[SummaryHeaderOrder.ToList().IndexOf("应出勤天")].ShouldBe(""); cells[SummaryHeaderOrder.ToList().IndexOf("旷工分钟")].ShouldBe(""); cells[^2].ShouldBe("");
        // 人工纠正次数记的是 HR 做过什么，与这一行的数字是否由系统算无关，人工核算行照样出数
        cells[^1].ShouldBe("0");
        cells[SummaryHeaderOrder.ToList().IndexOf("补卡次数")].ShouldBe(""); cells[SummaryHeaderOrder.ToList().IndexOf("请假时长(小时)")].ShouldBe("");
    }

    [Fact]
    public async Task Summary_Always_Has_The_Overtime_Column_And_Day_Rows_Get_One_Only_When_Some_Group_Counts_Overtime()
    {
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var restDay = new DateOnly(2025, 12, 6);
        await PunchAsync(AttendanceTestData.EmployeeAId, restDay, "08:00", "18:00");
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");
        var period = await GetRequiredService<PeriodManager>().GetRequiredAsync("2025-12");

        // 加班取核对结果，没开统计加班的组也可能有按申请记的加班，汇总总有这一列
        var (before, _) = await Exporter.BuildSummaryRowsAsync(period);
        before.IndexOf("加班时长(小时)").ShouldBe(before.IndexOf("实际出勤天") + 1);
        (await Exporter.BuildDayRowsAsync(period)).ShouldAllBe(r => !r.ContainsKey("加班(分钟)"));

        var groups = GetRequiredService<IAttendanceGroupRepository>(); var shifts = GetRequiredService<IShiftRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var group = await groups.GetAsync(groupId);
            foreach (var shift in await shifts.GetListByIdsAsync(group.WorkPattern.ReferencedShiftIds))
                await shifts.UpdateAsync(shift.SetOvertimeStartTime(new TimeSpan(18, 15, 0)));
            await groups.UpdateAsync(group.SetOvertimeEnabled(true));
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        var (headers, rows) = await Exporter.BuildSummaryRowsAsync(period);
        headers.IndexOf("加班时长(小时)").ShouldBe(headers.IndexOf("实际出勤天") + 1);
        var dayRows = await Exporter.BuildDayRowsAsync(period);
        var minutes = Convert.ToInt32(dayRows.Single(r => (string?)r["日期"] == "2025-12-06")["加班(分钟)"]);
        minutes.ShouldBeGreaterThan(0);
        Convert.ToDecimal(rows.Single()[headers.IndexOf("加班时长(小时)")]).ShouldBe(Math.Round(minutes / 60m, 2));
        PeriodExporter.DayHeadersFor(true).ShouldContain("加班(分钟)");
        dayRows.First().Keys.ShouldBe(PeriodExporter.DayHeadersFor(true));
    }

    [Fact]
    public async Task Presumed_Present_Row_Is_Labelled_And_Keeps_Its_Numbers()
    {
        var groupId = await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:30", "17:30");   // 系统口径下迟到
        var groups = GetRequiredService<IAttendanceGroupAppService>();
        var dto = await groups.GetAsync(groupId);
        await groups.UpdateAsync(groupId, new CreateUpdateAttendanceGroupDto
        {
            Code = dto.Code, Name = dto.Name, WorkPattern = dto.WorkPattern, HolidayCalendarCode = dto.HolidayCalendarCode,
            MakeupDeadlineHours = dto.MakeupDeadlineHours, GenerateIssues = dto.GenerateIssues, OvertimeRules = dto.OvertimeRules,
            SettlementMode = SettlementMode.PresumedPresent
        });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        var period = await GetRequiredService<PeriodManager>().GetRequiredAsync("2025-12");
        var (headers, rows) = await Exporter.BuildSummaryRowsAsync(period);
        var row = rows.Single();
        row[headers.IndexOf("核算方式")].ShouldBe("全勤推定");
        row[headers.IndexOf("应出勤天")].ShouldNotBeNull();
        row[headers.IndexOf("实际出勤天")].ShouldBe(row[headers.IndexOf("已核算天")]);
        row[headers.IndexOf("迟到次数")].ShouldBe(0);

        var dayRows = await Exporter.BuildDayRowsAsync(period);
        dayRows.ShouldContain(r => (string?)r["日类型"] == "工作日（全勤推定）");
    }

    [Fact]
    public async Task Exported_Rows_Keep_The_Month_Department_And_Show_The_Earliest_And_Latest_Punch_Leaving_Out_Voided_Ones()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var day = new DateOnly(2025, 12, 1);
        await PunchAsync(AttendanceTestData.EmployeeAId, day, "07:40", "07:55", "12:05", "17:35", "19:10");
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        var punches = await GetRequiredService<IPunchRecordRepository>().GetListByEmployeesAsync(new[] { AttendanceTestData.EmployeeAId }, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8), day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(16));
        var latest = punches.OrderBy(p => p.PunchTimeUtc).Last();
        await GetRequiredService<ICorrectionAppService>().CreateAsync(new CreateCorrectionInput { EmployeeId = AttendanceTestData.EmployeeAId, Kind = CorrectionKind.VoidPunch, PunchId = latest.Id, Reason = "代打卡，作废这张" });
        await _periods.SummarizeAsync("2025-12");
        // 汇总之后员工调了部门：月报仍按当月的部门出
        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var employee = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            employee.SetDepartments(new[] { (AttendanceTestData.DepartmentRootId, "研发中心") }, Guid.NewGuid);
            await employees.UpdateAsync(employee);
        });

        var period = await GetRequiredService<PeriodManager>().GetRequiredAsync("2025-12");
        var (headers, rows) = await Exporter.BuildSummaryRowsAsync(period);
        var days = await Exporter.BuildDayRowsAsync(period);

        headers.ShouldBe(SummaryHeaderOrder);
        var summary = rows.Single();
        summary[headers.IndexOf("部门")].ShouldBe("研发中心/平台组");
        summary[headers.IndexOf("在职状态")].ShouldBe("在职");
        days.ShouldAllBe(d => (string?)d["部门"] == "研发中心/平台组");

        var row = days.Single(r => (string?)r["日期"] == "2025-12-01");
        row["最早打卡"].ShouldBe("07:40");
        row["最晚打卡"].ShouldBe("17:35");
        // 两列排在各段进出之前；xlsx 按固定表头写，行里多出表头没有的键会被悄悄丢掉
        row.Keys.ShouldBe(PeriodExporter.DayHeaders);
        var keys = row.Keys.ToList();
        keys.IndexOf("最晚打卡").ShouldBe(keys.IndexOf("最早打卡") + 1);
        keys.IndexOf("段1进").ShouldBe(keys.IndexOf("最晚打卡") + 1);
    }

    [Fact]
    public async Task Pending_Shift_Mismatch_Day_Is_Counted_In_Its_Own_Column_And_Flagged_In_The_Day_Row()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var day = new DateOnly(2025, 12, 3);
        var punches = GetRequiredService<IPunchRecordRepository>();
        PunchRecord WeCom(string time, PunchType side)
        {
            var parts = time.Split(':');
            var utc = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(int.Parse(parts[0]) * 60 + int.Parse(parts[1]) - 8 * 60);
            return new PunchRecord(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, utc, PunchSource.WeCom, PunchKind.Normal, $"{AttendanceTestData.EmployeeAId:N}|{day:yyyyMMdd}|{time}", null, null).SetWeComMarks(side, WeComPunchMark.None);
        }
        // 白班排班，打卡却是夜班的样子：凌晨上班、早上下班，晚上再上班
        await WithUnitOfWorkAsync(async () =>
        {
            await punches.InsertAsync(WeCom("03:00", PunchType.CheckIn));
            await punches.InsertAsync(WeCom("08:07", PunchType.CheckOut));
            await punches.InsertAsync(WeCom("19:49", PunchType.CheckIn));
        });
        // 一张单盖住待处理的 12/3 上午和正常的 12/4 全天：逐单「本月计入」只能数 12/4，与月度汇总的请假天一致
        var leave = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "SP-MISMATCH", null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, day, day.AddDays(1), DayPart.Morning, DayPart.Afternoon, null, null, "1.5天", 1.5m, DurationUnit.Days);
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(leave));
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");
        var period = await GetRequiredService<PeriodManager>().GetRequiredAsync("2025-12");

        var (headers, rows) = await Exporter.BuildSummaryRowsAsync(period);
        var dayRows = await Exporter.BuildDayRowsAsync(period);
        var (requestHeaders, requestRows) = await Exporter.BuildRequestRowsAsync(period, new[] { AttendanceTestData.EmployeeAId });

        rows.Single()[headers.IndexOf("班次不符待处理(天)")].ShouldBe(1);
        ((string?)dayRows.Single(r => (string?)r["日期"] == "2025-12-03")["异常"]).ShouldContain("待处理，不计入月度汇总");
        Convert.ToDecimal(rows.Single()[headers.IndexOf("请假天")]).ShouldBe(1m);
        Convert.ToDecimal(requestRows.Single()[requestHeaders.IndexOf("本月计入(天)")]).ShouldBe(1m);
    }

    [Fact]
    public async Task Single_Employee_Export_States_Its_Scope_And_Lists_Every_Request_With_The_Days_That_Counted()
    {
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        var leaves = GetRequiredService<ILeaveRequestRepository>();
        var approved = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "SP-APPROVED", null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, new DateOnly(2025, 12, 2), new DateOnly(2025, 12, 2), DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1, DurationUnit.Days);
        var rejected = new LeaveRequest(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, "SP-REJECTED", null)
            .SetDetails(LeaveType.Sick, null, RequestGranularity.HalfDay, new DateOnly(2025, 12, 3), new DateOnly(2025, 12, 3), DayPart.Morning, DayPart.Afternoon, null, null, "1天", 1, DurationUnit.Days);
        rejected.SetStatus(ImportedRequestStatus.Rejected);
        await WithUnitOfWorkAsync(async () => { await leaves.InsertAsync(approved); await leaves.InsertAsync(rejected); });
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        async Task<MemoryStream> ReadAsync(IRemoteStreamContent file)
        {
            var stream = new MemoryStream(); await file.GetStream().CopyToAsync(stream); stream.Position = 0;
            return stream;
        }
        static Dictionary<string, string?> Notes(MemoryStream stream)
        {
            stream.Position = 0;
            return MiniExcel.Query(stream, useHeaderRow: true, sheetName: "说明").Cast<IDictionary<string, object>>().ToDictionary(r => r["项目"]?.ToString() ?? "", r => r["内容"]?.ToString());
        }
        var byDepartment = await _export.ExportAsync("2025-12", new GetPeriodExportInput { DepartmentIds = { AttendanceTestData.DepartmentChildId }, IncludeSubDepartments = false });
        using (var departmentFile = await ReadAsync(byDepartment)) Notes(departmentFile)["导出范围"].ShouldBe("部门：平台组（不含下级）");

        var xlsx = await _export.ExportAsync("2025-12", new GetPeriodExportInput { EmployeeId = AttendanceTestData.EmployeeAId });
        xlsx.FileName.ShouldMatch($@"^attendance-2025-12-{AttendanceTestData.EmployeeAWeComId}-draft-\d{{12}}\.xlsx$");
        using var ms = await ReadAsync(xlsx);
        Notes(ms)["导出范围"].ShouldBe($"员工：{AttendanceTestData.EmployeeAName}（{AttendanceTestData.EmployeeAWeComId}）");
        ms.Position = 0;
        MiniExcel.GetSheetNames(ms).ShouldBe(new[] { "月薪考勤统计", "迟到早退补卡", "加班汇总表", "加班申请明细", "月度汇总", "逐日明细", "申请记录", "人工纠正", "说明" });
        var rows = MiniExcel.Query(ms, useHeaderRow: true, sheetName: "申请记录").Cast<IDictionary<string, object>>().ToList();

        rows.Count.ShouldBe(2);
        var counted = rows.Single(r => (string)r["企微单号"] == "SP-APPROVED");
        counted["假别"].ShouldBe("事假"); counted["状态"].ShouldBe("已通过"); Convert.ToDecimal(counted["本月计入(天)"]).ShouldBe(1m); Convert.ToDecimal(counted["本月计入(小时)"]).ShouldBe(8m);
        counted["来源"].ShouldBe("企微"); counted["补单时间(本地)"].ShouldBeNull();
        // 驳回的单不参与核算，留空才不会被读成「算过了、计入 0 天」
        var notCounted = rows.Single(r => (string)r["企微单号"] == "SP-REJECTED");
        notCounted["状态"].ShouldBe("已驳回"); notCounted["本月计入(天)"].ShouldBeNull(); notCounted["本月计入(小时)"].ShouldBeNull();

        // 全员月报不带这一页：几百人的单子混在一起，HR 要看的是个人
        var all = await _export.ExportAsync("2025-12", new GetPeriodExportInput());
        using var allMs = new MemoryStream(); await all.GetStream().CopyToAsync(allMs); allMs.Position = 0;
        MiniExcel.GetSheetNames(allMs).ShouldNotContain("申请记录");
    }

    [Fact]
    public async Task Monthly_Report_Splits_People_Into_Four_Sheets_By_Their_Pay_Type_Snapshot()
    {
        // A 普工计时、B 未标记、C 计件且所在组人工核算；计时没有人
        var pieceId = Guid.NewGuid();
        var employees = GetRequiredService<IEmployeeRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var piece = new Employee(pieceId, null, "王五").SetPayType(PayType.Piece);
            piece.SetDepartment(AttendanceTestData.DepartmentChildId, "平台组", Guid.NewGuid);
            piece.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, "wangwu");
            await employees.InsertAsync(piece);
            var a = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            a.SetPayType(PayType.GeneralHourly).SetLaborEntity("示例制造有限公司").SetTitle("装配工");
            await employees.UpdateAsync(a);
        });
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await SeedGroupAsync(AttendanceTestData.EmployeeBId, new DateOnly(2025, 12, 1));
        var manualGroupId = await SeedGroupAsync(pieceId, new DateOnly(2025, 12, 1));
        var groups = GetRequiredService<IAttendanceGroupAppService>();
        var dto = await groups.GetAsync(manualGroupId);
        await groups.UpdateAsync(manualGroupId, new CreateUpdateAttendanceGroupDto
        {
            Code = dto.Code, Name = dto.Name, WorkPattern = dto.WorkPattern, HolidayCalendarCode = dto.HolidayCalendarCode,
            MakeupDeadlineHours = dto.MakeupDeadlineHours, GenerateIssues = dto.GenerateIssues, OvertimeRules = dto.OvertimeRules,
            SettlementMode = SettlementMode.Manual
        });
        await PunchAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1), "08:00", "17:30");
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        var xlsx = await _export.ExportAsync("2025-12", new GetPeriodExportInput());
        using var ms = new MemoryStream(); await xlsx.GetStream().CopyToAsync(ms); ms.Position = 0;
        MiniExcel.GetSheetNames(ms).Take(5).ShouldBe(new[] { "月薪考勤统计", "普工计时考勤统计", "计时考勤统计", "产品B计件（含支援）考勤", "迟到早退补卡" });
        List<IDictionary<string, object>> Sheet(string name)
        {
            ms.Position = 0;
            return MiniExcel.Query(ms, useHeaderRow: false, sheetName: name).Cast<IDictionary<string, object>>().ToList();
        }

        var monthly = Sheet("月薪考勤统计");
        monthly.Skip(3).Select(r => r["B"]).ShouldBe(new object[] { AttendanceTestData.EmployeeBName });

        var general = Sheet("普工计时考勤统计");
        general[0]["A"].ShouldBe("2025年12月普工计时考勤汇总表");
        general.Count.ShouldBe(4);
        general[3]["B"].ShouldBe(AttendanceTestData.EmployeeAName);
        general[3]["C"].ShouldBe("示例制造有限公司"); general[3]["H"].ShouldBe("装配工");
        // 应出勤天数(周一至周五)：12 月 23 个工作日全在周一至五，HR 要能直接求和
        general[3]["K"].ShouldNotBeOfType<string>(); Convert.ToDecimal(general[3]["K"]).ShouldBe(23m);

        // HR 表里是公式的列导出成公式：实际出勤(周一至周六) = 应出勤 − 月缺勤
        ms.Position = 0;
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
            zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/"))
                .Any(e => new StreamReader(e.Open()).ReadToEnd().Contains("<f>M4-Q4</f>")).ShouldBeTrue();

        var hourly = Sheet("计时考勤统计");
        hourly.Count.ShouldBe(3);
        hourly[2]["A"].ShouldBe("序号"); hourly[2]["AC"].ShouldBe("正常出勤工时(H)");

        // 人工核算的人数字列整行留空，不写 0
        var piece = Sheet("产品B计件（含支援）考勤");
        piece.Count.ShouldBe(4);
        piece[3]["B"].ShouldBe("王五");
        foreach (var column in new[] { "L", "M", "N", "O", "P", "Q", "AG" }) piece[3][column].ShouldBeNull(column);

        object? FullAttendance(List<IDictionary<string, object>> rows) => rows[3][rows[2].Single(x => (x.Value as string) == "全勤").Key];
        FullAttendance(general).ShouldBeNull();

        // 打开后一线表按 实际出勤(周一至周六) ≥ 应出勤(周一至周五) 填；A 只出勤 1 天，不到 23；月薪表与人工核算的人仍留空
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.HrReportFullAttendanceByWeekdayQuota, "true");
        var filled = await _export.ExportAsync("2025-12", new GetPeriodExportInput());
        ms.SetLength(0); await filled.GetStream().CopyToAsync(ms);
        FullAttendance(Sheet("普工计时考勤统计")).ShouldBe("否");
        FullAttendance(Sheet("月薪考勤统计")).ShouldBeNull();
        FullAttendance(Sheet("产品B计件（含支援）考勤")).ShouldBeNull();
    }

    [Fact]
    public async Task Late_Early_Penalty_Moves_Days_To_Personal_Leave_On_The_Hr_Sheets_Only()
    {
        // A 普工计时、B 月薪，12/1 都迟到 70 分钟
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var a = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            a.SetPayType(PayType.GeneralHourly);
            await employees.UpdateAsync(a);
            var b = await employees.GetAsync(AttendanceTestData.EmployeeBId);
            b.SetPayType(PayType.Monthly);
            await employees.UpdateAsync(b);
        });
        foreach (var id in new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId })
        {
            await SeedGroupAsync(id, new DateOnly(2025, 12, 1));
            await PunchAsync(id, new DateOnly(2025, 12, 1), "09:10", "17:30");
        }
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");

        async Task<(Dictionary<string, object> Monthly, Dictionary<string, object> Summary, Dictionary<string, object> General)> ExportAsync()
        {
            var xlsx = await _export.ExportAsync("2025-12", new GetPeriodExportInput());
            using var ms = new MemoryStream(); await xlsx.GetStream().CopyToAsync(ms);
            List<IDictionary<string, object>> Sheet(string name, bool header)
            {
                ms.Position = 0;
                return MiniExcel.Query(ms, useHeaderRow: header, sheetName: name).Cast<IDictionary<string, object>>().ToList();
            }
            Dictionary<string, object> PersonByHeader(string name)
            {
                var rows = Sheet(name, false);
                var person = rows.Skip(3).Single();
                return rows[2].Where(x => x.Value is not null)
                    .GroupBy(x => string.Concat(x.Value!.ToString()!.Where(c => !char.IsWhiteSpace(c))))
                    .ToDictionary(g => g.Key, g => person[g.First().Key]);
            }
            var summary = Sheet("月度汇总", true).Single(r => (string)r["姓名"] == AttendanceTestData.EmployeeBName);
            return (PersonByHeader("月薪考勤统计"), summary.ToDictionary(x => x.Key, x => x.Value), PersonByHeader("普工计时考勤统计"));
        }

        var before = await ExportAsync();
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.HrReportLateEarlyPenaltyThresholdMinutes, "60");
        await settings.SetGlobalAsync(AttendanceSettings.HrReportLateEarlyPenaltyDays, "0.5");
        var after = await ExportAsync();

        decimal Cell(Dictionary<string, object> row, string header) => row.TryGetValue(header, out var v) && v is not null ? Convert.ToDecimal(v) : 0m;
        Cell(after.Monthly, "事假天数").ShouldBe(Cell(before.Monthly, "事假天数") + 0.5m);
        Cell(after.Monthly, "实际出勤天数").ShouldBe(Cell(before.Monthly, "实际出勤天数") - 0.5m);
        Cell(after.Monthly, "总出勤天数").ShouldBe(Cell(before.Monthly, "总出勤天数") - 0.5m);
        Cell(after.Monthly, "月缺勤天数").ShouldBe(Cell(before.Monthly, "月缺勤天数") + 0.5m);
        Cell(after.Monthly, "验证列").ShouldBe(Cell(before.Monthly, "验证列"));
        Cell(after.Monthly, "迟到早退（分钟）").ShouldBe(70m);
        Cell(after.Monthly, "迟到早退（分钟）").ShouldBe(Cell(before.Monthly, "迟到早退（分钟）"));
        // 一线表同样折，只动事假与周一至六的列；月度汇总不折
        Cell(after.General, "事假天数").ShouldBe(Cell(before.General, "事假天数") + 0.5m);
        after.Summary.ShouldBe(before.Summary);

        // 个人页数字卡与各自那张表逐格一致，含折算
        var summaries = GetRequiredService<IPeriodSummaryAppService>();
        var monthly = (await summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeBId)).Summary!.ReportFigures!;
        (monthly.ActualDays, monthly.TotalDays, monthly.AbsenceDays, monthly.PenaltyDays).ShouldBe(
            (Cell(after.Monthly, "实际出勤天数"), (decimal?)Cell(after.Monthly, "总出勤天数"), Cell(after.Monthly, "月缺勤天数"), 0.5m));
        var general = (await summaries.GetEmployeeAsync("2025-12", AttendanceTestData.EmployeeAId)).Summary!.ReportFigures!;
        (general.WeekdayActualDays, general.ActualDays, general.AbsenceDays).ShouldBe(
            ((decimal?)Cell(after.General, "实际出勤天数(周一至周五）"), Cell(after.General, "实际出勤天数（周一至周六）"), Cell(after.General, "月缺勤总天数(周一至六）")));
    }

    [Fact]
    public async Task Makeup_Count_On_The_Four_Hr_Sheets_Includes_Missing_Cards_Only_When_The_Setting_Is_On()
    {
        // A 普工计时、B 月薪；汇总里都是补卡 1、缺进卡 1、缺出卡 2
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var a = await employees.GetAsync(AttendanceTestData.EmployeeAId);
            a.SetPayType(PayType.GeneralHourly);
            await employees.UpdateAsync(a);
            var b = await employees.GetAsync(AttendanceTestData.EmployeeBId);
            b.SetPayType(PayType.Monthly);
            await employees.UpdateAsync(b);
        });
        foreach (var id in new[] { AttendanceTestData.EmployeeAId, AttendanceTestData.EmployeeBId })
        {
            await SeedGroupAsync(id, new DateOnly(2025, 12, 1));
            await PunchAsync(id, new DateOnly(2025, 12, 1), "08:00", "17:30");
        }
        await _periods.RecalculateAsync("2025-12", new RecalculatePeriodInput()); await _periods.SummarizeAsync("2025-12");
        await WithUnitOfWorkAsync(async () =>
        {
            var summaries = GetRequiredService<IEmployeePeriodSummaryRepository>();
            foreach (var summary in await summaries.GetListAsync())
            {
                summary.Apply(new SummaryResult(summary.Figures with { MakeupCount = 1, MissingCheckInCount = 1, MissingCheckOutCount = 2 }, new List<LeaveTypeMinutes>()));
                await summaries.UpdateAsync(summary);
            }
        });

        async Task<(object? Monthly, object? General, Dictionary<string, object> Summary, IDictionary<string, object> Anomaly)> ExportAsync()
        {
            var xlsx = await _export.ExportAsync("2025-12", new GetPeriodExportInput());
            using var ms = new MemoryStream(); await xlsx.GetStream().CopyToAsync(ms);
            List<IDictionary<string, object>> Sheet(string name, bool header)
            {
                ms.Position = 0;
                return MiniExcel.Query(ms, useHeaderRow: header, sheetName: name).Cast<IDictionary<string, object>>().ToList();
            }
            object? MakeupCell(string name)
            {
                var rows = Sheet(name, false);
                var column = rows[2].Single(x => string.Concat((x.Value?.ToString() ?? "").Where(c => !char.IsWhiteSpace(c))) == "补卡次数").Key;
                return rows[3][column];
            }
            var summary = Sheet("月度汇总", true).Single(r => (string)r["姓名"] == AttendanceTestData.EmployeeBName);
            return (MakeupCell("月薪考勤统计"), MakeupCell("普工计时考勤统计"), summary.ToDictionary(x => x.Key, x => x.Value), Sheet("迟到早退补卡", false)[2]);
        }

        var off = await ExportAsync();
        Convert.ToInt32(off.Monthly).ShouldBe(1); Convert.ToInt32(off.General).ShouldBe(1);
        // 迟到早退补卡：补卡申请 = 已批的补卡，缺卡未补 = 缺进卡 + 缺出卡，缺卡共计 = 两者之和；与设置无关
        off.Anomaly["L"].ShouldNotBeOfType<string>();
        Convert.ToInt32(off.Anomaly["L"]).ShouldBe(1); Convert.ToInt32(off.Anomaly["M"]).ShouldBe(3); Convert.ToInt32(off.Anomaly["N"]).ShouldBe(4);

        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.HrReportMakeupCountIncludesMissingCards, "true");
        var on = await ExportAsync();
        Convert.ToInt32(on.Monthly).ShouldBe(4); Convert.ToInt32(on.General).ShouldBe(4);
        // 月度汇总仍分开列
        on.Summary.ShouldBe(off.Summary);
        Convert.ToInt32(on.Summary["补卡次数"]).ShouldBe(1); Convert.ToInt32(on.Summary["缺进卡次数"]).ShouldBe(1); Convert.ToInt32(on.Summary["缺出卡次数"]).ShouldBe(2);
    }

    [Fact]
    public async Task Every_Xlsx_Sheet_Keeps_Its_Header_When_There_Is_No_Data()
    {
        // 排了班但还没汇总：汇总、逐日、申请、纠正四页都没有数据
        await SeedGroupAsync(AttendanceTestData.EmployeeAId, new DateOnly(2025, 12, 1));
        await GetRequiredService<PeriodManager>().EnsurePeriodsAsync();

        var xlsx = await _export.ExportAsync("2025-12", new GetPeriodExportInput { EmployeeId = AttendanceTestData.EmployeeAId });
        using var ms = new MemoryStream(); await xlsx.GetStream().CopyToAsync(ms);

        foreach (var (sheet, first) in new[] { ("月度汇总", "企微账号"), ("逐日明细", "企微账号"), ("申请记录", "企微账号"), ("人工纠正", "企微账号"), ("说明", "项目") })
        {
            ms.Position = 0;
            var rows = MiniExcel.Query(ms, useHeaderRow: false, sheetName: sheet).Cast<IDictionary<string, object>>().ToList();
            rows.ShouldNotBeEmpty(sheet);
            rows[0]["A"].ShouldBe(first, sheet);
        }
        ms.Position = 0;
        MiniExcel.Query(ms, useHeaderRow: false, sheetName: "逐日明细").Cast<IDictionary<string, object>>().First().Values.ShouldBe(PeriodExporter.DayHeadersFor(true));
    }
}
