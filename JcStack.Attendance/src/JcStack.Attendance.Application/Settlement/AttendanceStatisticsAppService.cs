using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using Microsoft.AspNetCore.Authorization;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using Volo.Abp.Content;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Settlement;

/// <summary>
/// 考勤统计：开会汇报各部门迟到、缺卡、旷工与出勤率，找经常迟到的人。数字取周期汇总行（月报读的同一份），
/// 出勤率走 <see cref="PeriodSummaryAppService.ToReportFigures"/>，与个人页出勤卡、HR 版式表同一算法。只统计，不判罚。
/// </summary>
[Authorize(AttendancePermissions.Periods.Default)]
public class AttendanceStatisticsAppService : AttendanceAppService, IAttendanceStatisticsAppService
{
    private readonly PeriodManager _manager;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IEmployeeRepository _employees;
    private readonly IAttendanceDayRepository _days;
    private readonly LateEarlyPenaltyReader _penalty;

    public AttendanceStatisticsAppService(PeriodManager manager, IAttendancePeriodRepository periods, IEmployeePeriodSummaryRepository summaries,
        IEmployeeRepository employees, IAttendanceDayRepository days, LateEarlyPenaltyReader penalty)
    {
        _manager = manager; _periods = periods; _summaries = summaries; _employees = employees; _days = days; _penalty = penalty;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<AttendanceStatisticsDto> GetAsync(GetAttendanceStatisticsInput input)
    {
        var anchor = await _manager.GetRequiredAsync(input.Code);
        var months = Math.Clamp(input.Months, 1, AttendanceStatisticsConsts.MaxMonths);

        // 不论选几个月都读满三个月：迟到走势要看近三个月，只选一个月时「较上月」要上个月
        var periods = new List<(AttendancePeriod? Period, DateOnly From, DateOnly To)>();
        AttendancePeriod? current = anchor;
        DateOnly from = anchor.DateFrom, to = anchor.DateTo;
        for (var i = 0; i < AttendanceStatisticsConsts.MaxMonths; i++)
        {
            periods.Add((current, from, to));
            to = from.AddDays(-1);
            current = await _periods.GetContainingAsync(to);
            from = current?.DateFrom ?? new DateOnly(to.Year, to.Month, 1);
        }

        var penalty = await _penalty.GetAsync();
        var today = await _manager.GetTodayAsync();
        var entries = new List<StatisticsEntry>();
        var monthDtos = new List<StatisticsMonthDto>();
        for (var month = 0; month < periods.Count; month++)
        {
            var (period, dateFrom, dateTo) = periods[month];
            var selected = month < months;
            var dto = new StatisticsMonthDto { Code = period?.Code, DateFrom = dateFrom, DateTo = dateTo, Selected = selected };
            monthDtos.Insert(0, dto);
            if (period == null) continue;
            dto.IsClosed = period.IsClosed;
            dto.SummarizedAtUtc = period.SummarizedAtUtc;
            if (selected && !period.IsClosed)
            {
                var query = new IssueQuery { From = period.DateFrom, To = period.DateTo };
                dto.UnreviewedEmployees = await _days.GetIssueEmployeeCountAsync(query, false);
                dto.UnreviewedDays = await _days.GetIssueCountAsync(query, false);
            }
            if (period.SummarizedAtUtc == null) continue;
            var standard = await _manager.StandardWorkdayMinutesForAsync(period);
            var rows = await _summaries.GetListByPeriodAsync(period.Id);
            // 月份没过完：汇总行的应出勤按整月、实出勤只到今天，出勤率会被低估。改按同一套汇总算法截至昨天现算（今天的卡还没打完）；
            // 过完的月份照用汇总行，与月报一致
            Dictionary<Guid, SummaryResult>? asOf = null;
            if (!period.IsClosed && period.DateTo >= today)
            {
                dto.AsOf = today.AddDays(-1);
                asOf = await _manager.SummarizeAsOfAsync(period, dto.AsOf.Value,
                    rows.Where(r => r.SettlementMode != SettlementMode.Manual).ToDictionary(r => r.EmployeeId, r => r.PayType));
            }
            foreach (var s in rows)
            {
                var result = asOf?.GetValueOrDefault(s.EmployeeId);
                entries.Add(ToEntry(month, s, result?.Figures ?? s.Figures,
                    result?.LeaveByType.ToDictionary(x => x.LeaveType, x => x.Days) ?? s.LeaveByType.ToDictionary(x => x.LeaveType, x => x.Days), standard, penalty));
            }
        }

        var departmentOptions = AttendanceStatistics.People(entries, months, 1)
            .Select(p => p.Department).OfType<string>().Distinct().OrderBy(d => d, StringComparer.Ordinal).ToList();
        if (!string.IsNullOrWhiteSpace(input.Department))
        {
            var inDepartment = AttendanceStatistics.People(entries, months, 1)
                .Where(p => p.Department == input.Department).Select(p => p.EmployeeId).ToHashSet();
            entries = entries.Where(e => inDepartment.Contains(e.EmployeeId)).ToList();
        }

        var people = AttendanceStatistics.People(entries, months, AttendanceStatisticsConsts.MaxMonths);
        var employees = (await _employees.GetListByIdsAsync(people.Select(p => p.EmployeeId).ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        return new AttendanceStatisticsDto
        {
            Months = monthDtos,
            DepartmentOptions = departmentOptions,
            People = people.Select(p =>
            {
                var employee = employees.GetValueOrDefault(p.EmployeeId);
                return new StatisticsPersonDto
                {
                    EmployeeId = p.EmployeeId, Name = employee?.Name, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                    Department = p.Department, PayType = p.PayType, RateNumerator = p.RateNumerator, RateDenominator = p.RateDenominator, Rate = p.Rate,
                    LateCount = p.LateCount, LateMinutes = p.LateMinutes, EarlyLeaveCount = p.EarlyLeaveCount, MissingCount = p.MissingCount, AbsentDays = p.AbsentDays,
                    LateByMonth = p.LateByMonth.ToList()
                };
            }).OrderByDescending(p => p.LateCount).ThenBy(p => p.Department, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).ToList(),
            Departments = AttendanceStatistics.Departments(entries, months).Select(d => new StatisticsDepartmentDto
            {
                Department = d.Department, IsTotal = d.IsTotal, Headcount = d.Headcount, RateNumerator = d.RateNumerator, RateDenominator = d.RateDenominator, Rate = d.Rate,
                LateCount = d.LateCount, PreviousLateCount = d.PreviousLateCount, LateEmployees = d.LateEmployees,
                EarlyLeaveCount = d.EarlyLeaveCount, MissingCount = d.MissingCount, AbsentDays = d.AbsentDays
            }).ToList()
        };
    }

    private static StatisticsEntry ToEntry(int month, EmployeePeriodSummary s, SummaryFigures f, IReadOnlyDictionary<Request.LeaveType, decimal> leaveDays,
        int standardWorkdayMinutes, LateEarlyPenalty? penalty)
    {
        if (s.SettlementMode == SettlementMode.Manual)
            return new StatisticsEntry(month, s.EmployeeId, s.DepartmentName, s.PayType, true, 0m, 0, 0, 0, 0, 0, 0m);
        var report = PeriodSummaryAppService.ToReportFigures(s.PayType, f, leaveDays, standardWorkdayMinutes, penalty);
        return new StatisticsEntry(month, s.EmployeeId, s.DepartmentName, s.PayType, false, report.AttendanceRateNumerator, report.ScheduledDays,
            f.LateCount, f.LateMinutes, f.EarlyLeaveCount, f.MissingCheckInCount + f.MissingCheckOutCount, f.AbsentDays);
    }

    private static readonly string[] PeopleHeaders = { "姓名", "企微账号", "部门", "计薪方式", "出勤率", "出勤率分子", "出勤率分母", "迟到次数", "迟到分钟", "早退次数", "缺卡次数", "旷工天数" };
    private static readonly string[] DepartmentHeaders = { "部门", "在册人数", "出勤率", "出勤率分子", "出勤率分母", "迟到人次", "上月迟到人次", "有迟到的人", "人均迟到", "早退人次", "缺卡人次", "旷工天数" };

    [Authorize(AttendancePermissions.Periods.Export)]
    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportAsync(GetAttendanceStatisticsInput input)
    {
        var dto = await GetAsync(input);
        static decimal? Percent(decimal? rate) => rate is { } r ? Math.Round(r * 100m, 1, MidpointRounding.AwayFromZero) : null;
        var people = dto.People.Select(p => (IReadOnlyList<object?>)new List<object?>
        {
            p.Name, p.WeComAccount, p.Department, OvertimeReviewExporter.PayTypeName(p.PayType), Percent(p.Rate), p.RateNumerator, p.RateDenominator,
            p.LateCount, p.LateMinutes, p.EarlyLeaveCount, p.MissingCount, p.AbsentDays
        });
        var departments = dto.Departments.Select(d => (IReadOnlyList<object?>)new List<object?>
        {
            d.IsTotal ? "合计" : d.Department ?? "（无部门）", d.Headcount, Percent(d.Rate), d.RateNumerator, d.RateDenominator,
            d.LateCount, d.PreviousLateCount, d.LateEmployees, d.Headcount == 0 ? null : Math.Round((decimal)d.LateCount / d.Headcount, 1, MidpointRounding.AwayFromZero),
            d.EarlyLeaveCount, d.MissingCount, d.AbsentDays
        });
        var selected = dto.Months.Where(m => m.Selected).ToList();
        var notes = new List<IReadOnlyList<object?>>
        {
            new List<object?> { "期间", string.Join("、", selected.Select(m => $"{m.DateFrom:yyyy-MM-dd} – {m.DateTo:yyyy-MM-dd}")) },
            new List<object?> { "状态", string.Join("；", selected.Select(MonthStatus)) },
            new List<object?> { "部门", string.IsNullOrWhiteSpace(input.Department) ? "全部部门" : input.Department },
            new List<object?> { "数字来源", "周期汇总结果（与月报同一份），补卡通过、请假覆盖的已经不算" },
            new List<object?> { "出勤率", "每人按所在那张月报表的公式：普工计时、计时、计件按一线三张表各自的出勤率（含迟到早退累计折事假）；月薪 = 总出勤天数 ÷ 应出勤天数。部门与合计 = 分子之和 ÷ 分母之和。人工核算的人不进出勤率。部门出勤率与月薪出勤率的算法待 HR 确认（H62）" }
        };
        var sheets = new Dictionary<string, object>
        {
            ["人员"] = PeriodExporter.ToTable(PeopleHeaders, people),
            ["部门"] = PeriodExporter.ToTable(DepartmentHeaders, departments),
            ["说明"] = PeriodExporter.ToTable(new[] { "项目", "说明" }, notes)
        };
        var stream = new System.IO.MemoryStream();
        await MiniExcel.SaveAsAsync(stream, sheets, excelType: ExcelType.XLSX, configuration: new OpenXmlConfiguration { FreezeRowCount = 1, EnableAutoWidth = true, FastMode = true });
        stream.Position = 0;
        var suffix = input.Months > 1 ? $"-{input.Months}m" : string.Empty;
        return new RemoteStreamContent(stream, $"attendance-statistics-{input.Code}{suffix}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    private static string MonthStatus(StatisticsMonthDto m)
        => $"{m.DateFrom:yyyy-MM}：" + (m.Code == null ? "没有周期" : m.SummarizedAtUtc == null ? "未汇总" : m.IsClosed ? "已封账，正式数"
            : $"未封账，暂估（还有 {m.UnreviewedEmployees} 人、{m.UnreviewedDays} 天异常未复核）"
              + (m.AsOf is { } asOf ? $"；月份未结束，数字截至 {asOf:yyyy-MM-dd}" : string.Empty));
}
