using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Microsoft.AspNetCore.Authorization;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using Volo.Abp.Content;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class FrontlineWorkbenchAppService : AttendanceAppService, IFrontlineWorkbenchAppService
{
    private readonly PeriodManager _manager;
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IEmployeeRepository _employees;
    private readonly IFrontlineReconcileAppService _frontline;
    private readonly OvertimeReviewRows _overtimeRows;
    private readonly FrontlineClerkOvertime _clerkOvertime;

    public FrontlineWorkbenchAppService(PeriodManager manager, IEmployeePeriodSummaryRepository summaries, IEmployeeRepository employees,
        IFrontlineReconcileAppService frontline, OvertimeReviewRows overtimeRows, FrontlineClerkOvertime clerkOvertime)
    {
        _manager = manager; _summaries = summaries; _employees = employees; _frontline = frontline; _overtimeRows = overtimeRows; _clerkOvertime = clerkOvertime;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<FrontlineWorkbenchCountsDto> GetCountsAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => (await GetAsync(code, compareItems)).Counts;

    [DisableEntityChangeTracking]
    public virtual async Task<FrontlineWorkbenchDto> GetAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => (await BuildAsync(code, compareItems)).Dto;

    private async Task<(FrontlineWorkbenchDto Dto, FrontlineReconcileResultDto Clerk)> BuildAsync(string code, FrontlineCompareItems compareItems)
    {
        var period = await _manager.GetRequiredAsync(code);
        var clerk = await _frontline.GetAsync(period.Code, compareItems);
        _clerkOvertime.Remember(clerk);
        // 待核加班不按计薪方式筛：文员表里认出的月薪人员也在工作台上，他们的待核加班要一起数
        var overtime = await _overtimeRows.LoadAsync(period, new OvertimeReviewRows.Filter());
        var overtimeDays = overtime.Where(r => r.Pending)
            .GroupBy(r => r.Day.EmployeeId).ToDictionary(g => g.Key, g => g.Select(r => r.Day.Date).ToHashSet());
        var requested = overtime.Where(r => r.Day.Request != null)
            .GroupBy(r => r.Day.EmployeeId).ToDictionary(g => g.Key, g => g.Sum(r => r.Day.Request!.StatedMinutes));
        // 复核进度的分子：有人定过的加班天（一致的天没人定，不算进进度）
        var overtimeDecided = overtime.Where(r => !r.Pending && r.Basis != null)
            .GroupBy(r => r.Day.EmployeeId).ToDictionary(g => g.Key, g => g.Select(r => r.Day.Date).ToHashSet());

        var summaries = (await _summaries.GetListByPeriodAsync(period.Id)).ToDictionary(s => s.EmployeeId);
        var frontline = summaries.Values.Where(s => PayTypes.IsFrontline(s.PayType)).ToList();
        var clerkPeople = clerk.People.GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g.First());
        // 工作台的人：一线三类加上文员表里认出的人；只有待核加班的月薪人员留在加班标签里（计薪方式筛选）
        var ids = frontline.Select(s => s.EmployeeId).Concat(clerkPeople.Keys).Distinct().ToList();
        var employees = (await _employees.GetListByIdsAsync(ids, includeDetails: true)).ToDictionary(e => e.Id);

        var people = ids.Where(employees.ContainsKey).Select(id =>
        {
            var employee = employees[id];
            var summary = summaries.GetValueOrDefault(id);
            var person = clerkPeople.GetValueOrDefault(id);
            decimal? Clerk(string key) => person?.Totals.FirstOrDefault(t => t.Key == key)?.Theirs;
            bool Undecided(FrontlineDayDto d) => d.Decision == FrontlineDecision.None || d.DecisionStale;
            var days = person?.Days.Where(Undecided).ToList() ?? new List<FrontlineDayDto>();
            var regular = days.Where(d => (d.Issues & FrontlineComparer.RegularIssues) != 0).Select(d => d.Date).ToHashSet();
            var leave = days.Where(d => (d.Issues & FrontlineComparer.LeaveIssues) != 0).Select(d => d.Date).ToHashSet();
            var overtimePending = overtimeDays.GetValueOrDefault(id) ?? new HashSet<DateOnly>();
            var pendingDays = regular.Union(leave).Union(overtimePending).ToHashSet();
            var decided = (person?.Days ?? new List<FrontlineDayDto>())
                .Where(d => !Undecided(d) && (d.Issues & (FrontlineComparer.RegularIssues | FrontlineComparer.LeaveIssues)) != 0)
                .Select(d => d.Date)
                .Union(overtimeDecided.GetValueOrDefault(id) ?? new HashSet<DateOnly>())
                .Count(d => !pendingDays.Contains(d));
            return new FrontlineWorkbenchPersonDto
            {
                EmployeeId = id, Name = employee.Name, WeComAccount = employee.FindExternalId(ExternalIdProvider.WeCom),
                Department = summary?.DepartmentName ?? person?.Department, PayType = summary?.PayType ?? employee.PayType, Source = person?.Source,
                NotCompared = summary?.SettlementMode == SettlementMode.Manual,
                RegularClerk = Clerk(FrontlineComparer.WorkHoursKey), RegularSystem = Hours(summary?.Figures.TotalWorkMinutes), RegularPending = regular.Count,
                OvertimeClerk = Clerk(FrontlineComparer.OvertimeKey), OvertimeSystem = Hours(summary?.Figures.OvertimeMinutes),
                OvertimeRequested = requested.TryGetValue(id, out var requestedMinutes) ? Hours(requestedMinutes) : null, OvertimePending = overtimePending.Count,
                LeaveClerk = Clerk(FrontlineComparer.LeaveTotalKey), LeaveSystem = Hours(summary?.LeaveByType.Sum(l => l.Minutes)), LeavePending = leave.Count,
                LeaveSlipMissing = days.Count(d => FrontlineLeaveChase.Missing(d.Issues, d.OurLeaves.Sum(l => l.Minutes))),
                PendingDays = pendingDays.Count, DecidedDays = decided
            };
        })
        .OrderByDescending(p => p.PendingDays).ThenBy(p => p.Department, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();

        var dto = new FrontlineWorkbenchDto
        {
            PeriodCode = period.Code, CompareItems = compareItems,
            Scope = frontline.GroupBy(s => s.PayType!.Value).OrderBy(g => g.Key).Select(g => new FrontlinePayTypeCountDto { PayType = g.Key, Count = g.Count() }).ToList(),
            People = people,
            Counts = new FrontlineWorkbenchCountsDto
            {
                ClerkFileCount = clerk.Files.Count,
                PendingPeople = people.Count(p => p.PendingDays > 0),
                OvertimePendingPeople = people.Count(p => p.OvertimePending > 0),
                ClerkDifferPeople = clerk.People.Count(p => p.PendingDays > 0)
            }
        };
        return (dto, clerk);
    }

    private static decimal Hours(int? minutes) => FrontlineComparer.Round((minutes ?? 0) / 60m);

    private static readonly string[] SummaryHeaders =
    {
        "姓名", "企微账号", "部门", "计薪方式", "文员表", "正班·文员(H)", "正班·系统(H)", "正班待处理(天)", "加班·文员(H)", "加班·系统(H)", "加班待核(天)",
        "假勤·文员(H)", "假勤·系统(H)", "假勤待处理(天)", "待处理(天)"
    };

    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
    {
        var (dto, _) = await BuildAsync(code, compareItems);
        var rows = dto.People.Select(p => (IReadOnlyList<object?>)new List<object?>
        {
            p.Name, p.WeComAccount, p.Department, OvertimeReviewExporter.PayTypeName(p.PayType), p.Source,
            p.RegularClerk, p.RegularSystem, p.RegularPending, p.OvertimeClerk, p.OvertimeSystem, p.OvertimePending, p.LeaveClerk, p.LeaveSystem, p.LeavePending, p.PendingDays
        });
        var notes = Notes(new (string, string?)[]
        {
            ("文件", "一线工作台：一线人员本月正班、加班、假勤的文员表与系统合计对照，一人一行"),
            ("周期", dto.PeriodCode),
            ("导出范围", "工作台的全部人员（普工计时、计时、计件，加上文员表里认出的其他人），按待处理天数从多到少；不随页面上的搜索、状态与计薪方式筛选"),
            ("对比项", CompareItemsText(compareItems) + "。没勾的项不算差异，只因它对不上的天不计入待处理"),
            ("", null),
            ("部门、计薪方式", "取周期汇总时的部门与计薪方式；本周期没有汇总的人部门留空，计薪方式取员工现在的"),
            ("文员表", "这个人所在的文员表；不在任何文员表里留空"),
            ("正班·文员(H)、正班·系统(H)", "文员表的正班总时长与系统汇总的总工时"),
            ("加班·文员(H)、加班·系统(H)", "文员表的加班总时长与系统汇总的加班"),
            ("假勤·文员(H)、假勤·系统(H)", "文员表的请假总时长（合计列没填时按逐日请假符号折算）与系统各类请假之和"),
            ("文员列留空", "这个人不在文员表里，或文员表没有这一项合计"),
            ("正班待处理(天)、假勤待处理(天)", "文员表与系统在这一项对不上、HR 还没定（或文员表改过、之前的选择失效）的天"),
            ("加班待核(天)", "【加班】页签里待核对的天：还没核对，或与文员表不符"),
            ("待处理(天)", "以上三项待处理的天去重后的天数，一天几项都对不上只算一天"),
            ("小时", "各时长列按小时写，保留一位小数")
        });
        return await SaveAsync(new Dictionary<string, object>
        {
            ["一线核对"] = PeriodExporter.ToTable(SummaryHeaders, rows),
            ["说明"] = PeriodExporter.ToTable(new[] { "项目", "内容" }, notes)
        }, $"frontline-{dto.PeriodCode}.xlsx");
    }

    private static readonly string[] LeaveChaseHeaders = { "姓名", "企微账号", "部门", "日期", "星期", "文员写法", "文员表" };

    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportLeaveChaseAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
    {
        var (dto, clerk) = await BuildAsync(code, compareItems);
        var accounts = dto.People.ToDictionary(p => p.EmployeeId, p => p.WeComAccount);
        var rows = clerk.People
            .SelectMany(p => p.Days.Where(d => FrontlineLeaveChase.Missing(d.Issues, d.OurLeaves.Sum(l => l.Minutes)) && (d.Decision == FrontlineDecision.None || d.DecisionStale))
                .Select(d => (Person: p, Day: d)))
            .OrderBy(x => x.Person.Department, StringComparer.Ordinal).ThenBy(x => x.Person.Name, StringComparer.Ordinal).ThenBy(x => x.Day.Date)
            .Select(x => (IReadOnlyList<object?>)new List<object?>
            {
                x.Person.Name, accounts.GetValueOrDefault(x.Person.EmployeeId) ?? x.Person.WeComAccount, x.Person.Department,
                x.Day.Date.ToString("yyyy-MM-dd"), PeriodExporter.WeekdayName(x.Day.Date), x.Day.TheirText, x.Person.Source
            });
        var notes = Notes(new (string, string?)[]
        {
            ("文件", "催补假单名单：文员表记了请假、系统这天一点请假都没有的人与日期，多半是员工没提假单，要催补"),
            ("周期", dto.PeriodCode),
            ("导出范围", "全部文员表里这类还没定（或文员表改过、之前的选择失效）的天，导出时按现在的数据现算；时长或假别对不上、系统有假单的天不在里面"),
            ("对比项", CompareItemsText(compareItems)),
            ("", null),
            ("文员写法", "文员表这一天格子里的原文"),
            ("文员表", "这一行来自哪份文员表")
        });
        return await SaveAsync(new Dictionary<string, object>
        {
            ["催补假单"] = PeriodExporter.ToTable(LeaveChaseHeaders, rows),
            ["说明"] = PeriodExporter.ToTable(new[] { "项目", "内容" }, notes)
        }, $"leave-chase-{dto.PeriodCode}.xlsx");
    }

    private static IEnumerable<IReadOnlyList<object?>> Notes(IEnumerable<(string Item, string? Text)> notes)
        => notes.Select(n => (IReadOnlyList<object?>)new List<object?> { n.Item, n.Text });

    /// <summary>与页面【对比项】同一套叫法。</summary>
    private static string CompareItemsText(FrontlineCompareItems items)
    {
        var names = new (FrontlineCompareItems Item, string Name)[]
        {
            (FrontlineCompareItems.RegularHours, "正班工时"), (FrontlineCompareItems.Overtime, "加班"), (FrontlineCompareItems.LeaveDuration, "请假时长"),
            (FrontlineCompareItems.LeaveType, "假别"), (FrontlineCompareItems.Holiday, "节假日"), (FrontlineCompareItems.Absent, "旷工"), (FrontlineCompareItems.WorkDays, "出勤天数")
        }.Where(x => items.HasFlag(x.Item)).Select(x => x.Name).ToList();
        return names.Count == 0 ? "导出时没有勾选任何对比项" : "导出时勾选的：" + string.Join("、", names);
    }

    private static async Task<IRemoteStreamContent> SaveAsync(Dictionary<string, object> sheets, string fileName)
    {
        var stream = new System.IO.MemoryStream();
        await MiniExcel.SaveAsAsync(stream, sheets, excelType: ExcelType.XLSX, configuration: new OpenXmlConfiguration { FreezeRowCount = 1, EnableAutoWidth = true, FastMode = true });
        stream.Position = 0;
        return new RemoteStreamContent(stream, fileName, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }
}
