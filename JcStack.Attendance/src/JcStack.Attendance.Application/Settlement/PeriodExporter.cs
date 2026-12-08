using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Localization;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Users;
using JcStack.Attendance.Sync;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.Localization;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Localization;
using Volo.Abp.Settings;
using JcStack.Attendance.Settings;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Settlement;

/// <summary>周期导出的行数据组装：月度汇总/配置异常复用同一套 (表头, 行) 结构供 CSV 与 xlsx 共用；逐日明细与异常导出只出 xlsx。
/// 员工以企微账号 + 姓名定位：导入不带工号，工号列在真实数据里是空的。</summary>
public class PeriodExporter : ITransientDependency
{
    private static readonly LeaveType[] LeaveColumnOrder = { LeaveType.Sick, LeaveType.Annual, LeaveType.Personal, LeaveType.Maternity, LeaveType.Paternity, LeaveType.Bereavement, LeaveType.Marriage, LeaveType.WorkInjury, LeaveType.CompensatoryTime, LeaveType.CompanyAnnual, LeaveType.Other };

    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly EmployeePeriodDaysBuilder _daysBuilder;
    private readonly IRecalculationRunRepository _runs;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceGroupRepository _groups;
    private readonly SetupIssueFinder _finder;
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionPresenter _presenter;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClock _clock;
    private readonly IStringLocalizer<AttendanceResource> _localizer;
    private readonly MakeupCutoffCalendar _cutoffs;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly PeriodManager _periods;
    private readonly PeriodFreshnessChecker _freshness;
    private readonly OffSchedulePunchDayCounter _offSchedule;
    private readonly ISyncRunRepository _syncRuns;
    private readonly ISettingProvider _settings;
    private readonly IUserDisplayNameResolver _userNames;
    private readonly LateEarlyPenaltyReader _penalties;
    private readonly PendingRequestKinds _pendingKinds;

    public PeriodExporter(IEmployeePeriodSummaryRepository summaries, IEmployeeRepository employees, IDepartmentRepository departments, EmployeePeriodDaysBuilder daysBuilder,
        IRecalculationRunRepository runs, IAttendanceDayRepository days, IEmployeeDayScheduleRepository schedules, IAttendanceGroupRepository groups, SetupIssueFinder finder,
        ICorrectionRepository corrections, CorrectionPresenter presenter,
        ITenantTimeZoneProvider tenantTimeZone, IClock clock, IStringLocalizer<AttendanceResource> localizer, MakeupCutoffCalendar cutoffs,
        ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips, PeriodManager periods,
        PeriodFreshnessChecker freshness, OffSchedulePunchDayCounter offSchedule, ISyncRunRepository syncRuns, ISettingProvider settings, IUserDisplayNameResolver userNames,
        LateEarlyPenaltyReader penalties, PendingRequestKinds pendingKinds)
    {
        _penalties = penalties; _pendingKinds = pendingKinds;
        _summaries = summaries; _employees = employees; _departments = departments; _daysBuilder = daysBuilder;
        _runs = runs; _days = days; _schedules = schedules; _groups = groups; _finder = finder; _corrections = corrections; _presenter = presenter; _tenantTimeZone = tenantTimeZone; _clock = clock; _localizer = localizer; _cutoffs = cutoffs;
        _leaves = leaves; _outings = outings; _trips = trips; _periods = periods; _freshness = freshness; _offSchedule = offSchedule; _syncRuns = syncRuns; _settings = settings; _userNames = userNames;
    }

    /// <summary><paramref name="employeeIds"/> 为 null 表示不限员工。</summary>
    public virtual async Task<(List<string> Headers, List<List<object?>> Rows)> BuildSummaryRowsAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var headers = new List<string>
        {
            "企微账号", "姓名", "部门", "考勤组", "入职日期", "离职日期", "在职状态", "核算方式", "计薪方式", "应出勤天", "已核算天", "实际出勤天", "总出勤天", "应出勤(周一至五)", "实际出勤(周一至五)", "总出勤(周一至五)", "法定假期(天)", "不在职(天)", "调班差异(天)", "调休算出勤(天)", "班次不符待处理(天)", "没排班有打卡(天)", "旷工天", "旷工分钟", "请假天",
            "病假天", "年假天", "事假天", "产假天", "陪产假天", "丧假天", "婚假天", "工伤天", "调休天", "公司年假天", "其他假天", "请假时长(小时)",
            "外出天", "出差天", "迟到次数", "迟到分钟", "早退次数", "早退分钟", "缺进卡次数", "缺出卡次数", "补卡次数", "异常天数", "总工时(小时)", "人工纠正(次)"
        };
        // 加班取核对结果，没开统计加班的组的人也可能有按申请记的加班，所以这一列总在
        var overtimeColumn = headers.IndexOf("实际出勤天") + 1;
        headers.Insert(overtimeColumn, "加班时长(小时)");
        var summaries = await LoadSummariesAsync(period, employeeIds);
        if (summaries.Count == 0) return (headers, new List<List<object?>>());

        var employees = await LoadEmployeesAsync(summaries.Select(s => s.EmployeeId));
        var correctionCounts = (await _corrections.GetListInRangeAsync(period.DateFrom, period.DateTo, activeOnly: true))
            .GroupBy(c => c.EmployeeId).ToDictionary(g => g.Key, g => g.Count());
        var offSchedule = await _offSchedule.CountAsync(period, employeeIds);

        var rows = OrderForReading(summaries, employees)
            .Select(s =>
            {
                var e = employees.GetValueOrDefault(s.EmployeeId);
                var leaveDays = s.LeaveByType.ToDictionary(x => x.LeaveType, x => x.Days);
                var manual = s.SettlementMode == SettlementMode.Manual;
                // 人工核算的行数字留空而不是 0：0 会被当成「算过了、没有」，空才是「不由系统算」
                object? N(object? value) => manual ? null : value;
                var row = new List<object?>
                {
                    // 部门与考勤组取汇总时的快照：翻已封账的月份要看那个月的归属，而不是今天的
                    WeComAccount(e), e?.Name, s.DepartmentName, s.AttendanceGroupName,
                    e?.HireDate, e?.LeaveDate, e == null ? null : DescribeEmployeeStatus(e.Status), DescribeSettlementMode(s.SettlementMode), DescribePayType(s.PayType),
                    N(s.Figures.ScheduledDays), N(s.Figures.CalculatedDays), N(s.Figures.ActualWorkDays), N(s.Figures.TotalAttendanceDays),
                    N(s.Figures.WeekdayScheduledDays), N(s.Figures.WeekdayActualWorkDays), N(s.Figures.WeekdayTotalAttendanceDays), N(s.Figures.PublicHolidayDays), N(s.Figures.NotEmployedDays), N(s.Figures.ScheduleAdjustmentDays), N(s.Figures.PaidRestDays), N(s.Figures.ShiftMismatchPendingDays),
                    // 打卡事实，不是核算结果：人工核算的人也照列
                    offSchedule.GetValueOrDefault(s.EmployeeId), N(s.Figures.AbsentDays), N(s.Figures.AbsentMinutes), N(s.Figures.LeaveDays)
                };
                row.Insert(overtimeColumn, N(Math.Round(s.Figures.OvertimeMinutes / 60m, 2)));
                row.AddRange(LeaveColumnOrder.Select(lt => N(leaveDays.GetValueOrDefault(lt, 0m))));
                row.Add(N(Hours(s.Figures.LeaveMinutes)));
                row.AddRange(new[] { N(s.Figures.OutingDays), N(s.Figures.BusinessTripDays), N(s.Figures.LateCount), N(s.Figures.LateMinutes), N(s.Figures.EarlyLeaveCount), N(s.Figures.EarlyLeaveMinutes), N(s.Figures.MissingCheckInCount), N(s.Figures.MissingCheckOutCount), N(s.Figures.MakeupCount), N(s.Figures.IssueDays), N(Math.Round(s.Figures.TotalWorkMinutes / 60m, 2)) });
                // 人工纠正对人工核算的行同样有意义：它记录的是 HR 做过什么，与这一行的数字是否由系统算无关
                row.Add(correctionCounts.GetValueOrDefault(s.EmployeeId, 0));
                return row;
            }).ToList();
        return (headers, rows);
    }

    /// <summary>HR 格式的月报行，属性名与模板 <c>hr-monthly-report.xlsx</c> 的占位符一一对应。
    /// 数字列用可空数值类型而不是 object：模板填充按属性类型定单元格类型，否则第一行为空的列整列被写成文本，HR 复制出去没法求和。</summary>
    public sealed class HrReportRow
    {
        public int Index { get; init; }
        public string? Name { get; init; }
        public string? Company { get; init; }
        public string? Group { get; init; }
        public string Level1 { get; init; } = "/";
        public string Level2 { get; init; } = "/";
        public string Level3 { get; init; } = "/";
        /// <summary>日期序列值，由模板单元格的日期格式显示；填 DateTime 会被写成文本。没有日期时留空而不是「/」，同一列不能既是日期又是文本。</summary>
        public double? HireDate { get; init; }
        public double? LeaveDate { get; init; }
        public int? ScheduledDays { get; init; }
        public decimal? ActualDays { get; init; }
        public decimal? AnnualDays { get; init; }
        public int? PublicHolidayDays { get; init; }
        public decimal? MarriageDays { get; init; }
        public decimal? PaternityDays { get; init; }
        public decimal? MaternityDays { get; init; }
        public decimal? BereavementDays { get; init; }
        public decimal? TotalDays { get; init; }
        public decimal? AbsenceDays { get; init; }
        public decimal? PersonalDays { get; init; }
        public decimal? AbsentDays { get; init; }
        public decimal? SickDays { get; init; }
        public decimal? Check { get; init; }
        public string? FullAttendance { get; init; }
        public int? MakeupCount { get; init; }
        public int? LateEarlyMinutes { get; init; }
        public decimal? OvertimeHours { get; init; }
    }

    /// <summary>验证列加进来的假别，即「月薪考勤统计」里单独成列的那几种：司龄假（年假）、事假、病假、婚假、陪产假、产假、丧假。</summary>
    private static readonly LeaveType[] HrCheckLeaveTypes =
        { LeaveType.Annual, LeaveType.Personal, LeaveType.Sick, LeaveType.Marriage, LeaveType.Paternity, LeaveType.Maternity, LeaveType.Bereavement };

    /// <summary>验证列 = 实际出勤 + 法定假 + 旷工 + 表里各假别列之和，HR 拿它与应出勤对：
    /// 对不上说明有天数没落在这些列里（还没核算、班次不符待处理，或工伤、调休等没有单独成列的假）。
    /// 月中入职、离职的人有不在职的天，调过班的人有调班差异或调休算出勤的天，这些天不在任何一列里，验证列改用总出勤 + 月缺勤。</summary>
    /// <param name="penaltyDays">迟到早退累计折掉的天数：从实际出勤、总出勤里减去，加到事假与月缺勤里。</param>
    internal static decimal HrCheckDays(SummaryFigures figures, IReadOnlyDictionary<LeaveType, decimal> leaveDays, decimal penaltyDays = 0m)
        => figures.NotEmployedDays > 0 || figures.ScheduleAdjustmentDays != 0 || figures.PaidRestDays > 0
            ? figures.TotalAttendanceDays - penaltyDays + figures.AbsenceDays + penaltyDays
            : figures.ActualWorkDays - penaltyDays + figures.PublicHolidayDays + figures.AbsentDays
              + HrCheckLeaveTypes.Sum(type => leaveDays.GetValueOrDefault(type, 0m)) + penaltyDays;

    /// <summary>一张 HR 版式表里的一个人：汇总行、员工与表里各列共用的取法。</summary>
    private sealed class HrSheetPerson
    {
        public required EmployeePeriodSummary Summary { get; init; }
        public Employee? Employee { get; init; }
        public required string? Company { get; init; }
        public required IReadOnlyDictionary<LeaveType, decimal> LeaveDays { get; init; }
        public bool MakeupIncludesMissingCards { get; init; }
        public bool Manual => Summary.SettlementMode == SettlementMode.Manual;
        public decimal? Days(decimal value) => Manual || value == 0m ? null : value;
        public int? Count(int value) => Manual || value == 0 ? null : value;
        public decimal? Hours(int minutes) => Days(Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero));
        /// <summary>HR 格式表的「补卡次数」：设置打开时含未补的缺卡（缺进卡加缺出卡）。</summary>
        public int? MakeupCount()
        {
            var f = Summary.Figures;
            return Count(f.MakeupCount + (MakeupIncludesMissingCards ? f.MissingCheckInCount + f.MissingCheckOutCount : 0));
        }
        public decimal? Leave(LeaveType type) => Days(LeaveDays.GetValueOrDefault(type, 0m));
        /// <summary>兼任多个部门的人取第一个部门的路径，没有的层级填「/」。</summary>
        public string Level(int i)
        {
            var levels = (Summary.DepartmentName ?? "").Split('；')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
            return i < levels.Length ? levels[i] : "/";
        }
        public static double? Date(DateOnly? date) => date?.ToDateTime(TimeOnly.MinValue).ToOADate();
    }

    /// <summary>落在这张表里的人，按 <see cref="OrderForReading"/> 排好；序号各表从 1 起。
    /// 公司取汇总时的劳动关系主体快照，没有时取考勤设置里的花名册根部门。</summary>
    private async Task<List<HrSheetPerson>> LoadHrSheetPeopleAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds, Func<PayType?, bool> onSheet)
    {
        var summaries = (await LoadSummariesAsync(period, employeeIds)).Where(s => onSheet(s.PayType)).ToList();
        if (summaries.Count == 0) return new List<HrSheetPerson>();
        var employees = await LoadEmployeesAsync(summaries.Select(s => s.EmployeeId));
        var rootDepartment = await _settings.GetOrNullAsync(AttendanceSettings.ImportHrRosterRootDepartment);
        var makeupIncludesMissing = await _settings.IsTrueAsync(AttendanceSettings.HrReportMakeupCountIncludesMissingCards);
        return OrderForReading(summaries, employees).Select(s => new HrSheetPerson
        {
            Summary = s, Employee = employees.GetValueOrDefault(s.EmployeeId), Company = s.LaborEntity ?? rootDepartment,
            LeaveDays = s.LeaveByType.ToDictionary(x => x.LeaveType, x => x.Days), MakeupIncludesMissingCards = makeupIncludesMissing
        }).ToList();
    }

    /// <summary>司龄假即年假；全勤由 HR 自己判定，留空。只含计薪方式为月薪或未标记的人。
    /// 为 0 的天数与次数留空、没有的部门层级填「/」，与 HR 手工表的填法一致。</summary>
    public virtual async Task<List<HrReportRow>> BuildHrReportRowsAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var people = await LoadHrSheetPeopleAsync(period, employeeIds, payType => payType is null or PayType.Monthly);
        var penalty = await LoadLateEarlyPenaltyAsync();
        return people.Select((p, index) =>
        {
            var f = p.Summary.Figures;
            var manual = p.Manual;
            var sheet = MonthlySheetCalculator.Calculate(f, manual ? null : penalty);
            var penaltyDays = sheet.PenaltyDays;
            return new HrReportRow
            {
                Index = index + 1, Name = p.Employee?.Name, Company = p.Company, Group = p.Summary.AttendanceGroupName,
                Level1 = p.Level(0), Level2 = p.Level(1), Level3 = p.Level(2), HireDate = HrSheetPerson.Date(p.Employee?.HireDate), LeaveDate = HrSheetPerson.Date(p.Employee?.LeaveDate),
                // 应出勤、实际出勤、总出勤为 0 也照写：0 是结果，不是「没有」
                ScheduledDays = manual ? null : f.ScheduledDays, ActualDays = manual ? null : sheet.Actual, TotalDays = manual ? null : sheet.Total,
                AnnualDays = p.Leave(LeaveType.Annual), PublicHolidayDays = p.Count(f.PublicHolidayDays), MarriageDays = p.Leave(LeaveType.Marriage),
                PaternityDays = p.Leave(LeaveType.Paternity), MaternityDays = p.Leave(LeaveType.Maternity), BereavementDays = p.Leave(LeaveType.Bereavement),
                AbsenceDays = p.Days(sheet.Absence), PersonalDays = p.Days(p.LeaveDays.GetValueOrDefault(LeaveType.Personal, 0m) + penaltyDays), AbsentDays = p.Days(f.AbsentDays), SickDays = p.Leave(LeaveType.Sick),
                Check = manual ? null : HrCheckDays(f, p.LeaveDays, penaltyDays),
                MakeupCount = p.MakeupCount(), LateEarlyMinutes = p.Count(f.LateMinutes + f.EarlyLeaveMinutes),
                OvertimeHours = p.Hours(f.OvertimeMinutes)
            };
        }).ToList();
    }

    private Task<LateEarlyPenalty?> LoadLateEarlyPenaltyAsync()
        => _penalties.GetAsync();

    /// <summary>一线三张表（普工计时、计时、计件）共有的列，属性名与各自模板的占位符对应；数字列用可空数值类型，理由同 <see cref="HrReportRow"/>。
    /// 备注、四级部门、支援出勤各列系统没有数，模板里只有表头、没有占位符。计件表的三列「支援…加班」填本人的全部加班。</summary>
    public abstract class FrontlineReportRow
    {
        public int Index { get; set; }
        public string? Name { get; set; }
        public string? Company { get; set; }
        public string? Group { get; set; }
        public string Level1 { get; set; } = "/";
        public string Level2 { get; set; } = "/";
        public string Level3 { get; set; } = "/";
        public string? Title { get; set; }
        public double? HireDate { get; set; }
        public double? LeaveDate { get; set; }
        public int? WeekdayScheduledDays { get; set; }
        public decimal? WeekdayActualDays { get; set; }
        public int? ScheduledDays { get; set; }
        public decimal? ActualDays { get; set; }
        /// <summary>0–1 的小数，由模板单元格的百分比格式显示。</summary>
        public decimal? AttendanceRate { get; set; }
        public decimal? WeekdayAbsenceDays { get; set; }
        public decimal? AbsenceDays { get; set; }
        public decimal? PersonalDays { get; set; }
        public decimal? AnnualDays { get; set; }
        public int? PublicHolidayDays { get; set; }
        public decimal? AbsentDays { get; set; }
        public decimal? BereavementDays { get; set; }
        public decimal? SickDays { get; set; }
        public int? LateEarlyMinutes { get; set; }
        public int? MakeupCount { get; set; }
        /// <summary>「是」或「否」；设置关闭、人工核算或应出勤(周一至周五) 为 0 时留空。</summary>
        public string? FullAttendance { get; set; }
        public decimal? OvertimeHours { get; set; }
        /// <summary>加班里日期落在周一至五的部分，对应「周一至周五晚上」。</summary>
        public decimal? WeekdayOvertimeHours { get; set; }
        /// <summary>加班里日期落在周六、周日的部分，对应「周六日全天」。</summary>
        public decimal? WeekendOvertimeHours { get; set; }
    }

    /// <summary>模板 <c>hr-general-hourly-report.xlsx</c> 的一行。</summary>
    public sealed class GeneralHourlyReportRow : FrontlineReportRow
    {
        public decimal? WorkInjuryDays { get; set; }
        public decimal? MarriageDays { get; set; }
        public decimal? WeekdayCheck { get; set; }
        public decimal? Check { get; set; }
    }

    /// <summary>模板 <c>hr-hourly-report.xlsx</c> 的一行。</summary>
    public sealed class HourlyReportRow : FrontlineReportRow
    {
        public decimal? WorkInjuryDays { get; set; }
        public decimal? WeekdayCheck { get; set; }
        public decimal? Check { get; set; }
        public decimal? NormalHours { get; set; }
    }

    /// <summary>模板 <c>hr-piece-report.xlsx</c> 的一行。</summary>
    public sealed class PieceReportRow : FrontlineReportRow
    {
        public decimal? MarriageDays { get; set; }
    }

    /// <summary>快照为 <paramref name="payType"/> 的人。换算出来的列都取自 <see cref="FrontlineSheetCalculator"/>；
    /// 应出勤、实际出勤为 0 照写，月缺勤含 0 与负数照写，假别天数、旷工、补卡、迟到早退为 0 留空，人工核算的人数字列整行留空。</summary>
    public virtual async Task<List<FrontlineReportRow>> BuildFrontlineReportRowsAsync(AttendancePeriod period, PayType payType, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var people = await LoadHrSheetPeopleAsync(period, employeeIds, snapshot => snapshot == payType);
        if (people.Count == 0) return new List<FrontlineReportRow>();
        var standardMinutes = await _periods.StandardWorkdayMinutesForAsync(period);
        var fillFullAttendance = await _settings.IsTrueAsync(AttendanceSettings.HrReportFullAttendanceByWeekdayQuota);
        var penalty = await LoadLateEarlyPenaltyAsync();
        return people.Select((p, index) =>
        {
            var f = p.Summary.Figures;
            var manual = p.Manual;
            var penaltyDays = manual ? 0m : penalty?.DaysFor(f.LateMinutes, f.EarlyLeaveMinutes) ?? 0m;
            var sheet = FrontlineSheetCalculator.Calculate(payType, f, p.LeaveDays, standardMinutes, penaltyDays);
            FrontlineReportRow row = payType switch
            {
                PayType.GeneralHourly => new GeneralHourlyReportRow
                {
                    WorkInjuryDays = p.Leave(LeaveType.WorkInjury), MarriageDays = p.Leave(LeaveType.Marriage),
                    WeekdayCheck = manual ? null : sheet.WeekdayCheck, Check = manual ? null : sheet.Check
                },
                PayType.Hourly => new HourlyReportRow
                {
                    WorkInjuryDays = p.Leave(LeaveType.WorkInjury),
                    WeekdayCheck = manual ? null : sheet.WeekdayCheck, Check = manual ? null : sheet.Check, NormalHours = manual ? null : sheet.NormalHours
                },
                _ => new PieceReportRow { MarriageDays = p.Leave(LeaveType.Marriage) }
            };
            row.Index = index + 1; row.Name = p.Employee?.Name; row.Company = p.Company; row.Group = p.Summary.AttendanceGroupName;
            row.Level1 = p.Level(0); row.Level2 = p.Level(1); row.Level3 = p.Level(2); row.Title = p.Employee?.Title;
            row.HireDate = HrSheetPerson.Date(p.Employee?.HireDate); row.LeaveDate = HrSheetPerson.Date(p.Employee?.LeaveDate);
            if (!manual)
            {
                row.WeekdayScheduledDays = sheet.WeekdayScheduled; row.WeekdayActualDays = sheet.WeekdayActual;
                row.ScheduledDays = sheet.Scheduled; row.ActualDays = sheet.Actual; row.AttendanceRate = sheet.AttendanceRate;
                row.WeekdayAbsenceDays = sheet.WeekdayAbsence; row.AbsenceDays = sheet.Absence;
                if (fillFullAttendance)
                    row.FullAttendance = FrontlineSheetCalculator.FullAttendance(sheet.Actual, sheet.WeekdayScheduled) switch { true => "是", false => "否", null => null };
            }
            row.PersonalDays = p.Days(p.LeaveDays.GetValueOrDefault(LeaveType.Personal, 0m) + sheet.PenaltyDays); row.AnnualDays = p.Leave(LeaveType.Annual); row.PublicHolidayDays = p.Count(f.PublicHolidayDays);
            row.AbsentDays = p.Days(f.AbsentDays); row.BereavementDays = p.Leave(LeaveType.Bereavement); row.SickDays = p.Leave(LeaveType.Sick);
            row.LateEarlyMinutes = p.Count(f.LateMinutes + f.EarlyLeaveMinutes); row.MakeupCount = p.MakeupCount();
            row.OvertimeHours = p.Hours(f.OvertimeMinutes); row.WeekdayOvertimeHours = p.Hours(f.WeekdayOvertimeMinutes);
            row.WeekendOvertimeHours = p.Hours(f.SaturdayOvertimeMinutes + f.SundayOvertimeMinutes);
            return row;
        }).ToList();
    }

    public const string HrReportSheetName = "月薪考勤统计";
    public const string GeneralHourlySheetName = "普工计时考勤统计";
    public const string HourlySheetName = "计时考勤统计";
    public const string PieceSheetName = "产品B计件（含支援）考勤";
    /// <summary>一线三张表的数据从第 4 行起：标题、分组表头、列名各占一行。</summary>
    private const int FrontlineFirstDataRow = 4;

    /// <summary>按 HR 人工核算表的版式出四张表（标题、分组表头、列名、样式都在模板里），HR 可以整块复制出去。
    /// 每人按计薪方式快照落在其中一张，未标记的在「月薪考勤统计」。</summary>
    /// <param name="personal">个人导出只出本人所在的那一张；否则四张都出，没有人的表只有表头。</param>
    private async Task<List<(string SheetName, MemoryStream Sheet)>> WriteHrReportsAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds, bool personal)
    {
        var year = period.DateTo.Year; var month = period.DateTo.Month;
        var reports = new List<(string SheetName, string Template, string Title, System.Collections.IList Rows)>
        {
            (HrReportSheetName, "hr-monthly-report.xlsx", $"{year}年{month}月薪员工考勤汇总表", await BuildHrReportRowsAsync(period, employeeIds)),
            (GeneralHourlySheetName, "hr-general-hourly-report.xlsx", $"{year}年{month}月普工计时考勤汇总表",
                (await BuildFrontlineReportRowsAsync(period, PayType.GeneralHourly, employeeIds)).Cast<GeneralHourlyReportRow>().ToList()),
            (HourlySheetName, "hr-hourly-report.xlsx", $"{year}年{month}月计时员工考勤汇总表",
                (await BuildFrontlineReportRowsAsync(period, PayType.Hourly, employeeIds)).Cast<HourlyReportRow>().ToList()),
            (PieceSheetName, "hr-piece-report.xlsx", $"{year}年{month}月计件员工考勤汇总表",
                (await BuildFrontlineReportRowsAsync(period, PayType.Piece, employeeIds)).Cast<PieceReportRow>().ToList())
        };
        if (personal)
        {
            var withRows = reports.Where(r => r.Rows.Count > 0).ToList();
            // 本人没有汇总行时仍出月薪表的表头，免得 HR 版式整张缺失
            reports = withRows.Count > 0 ? withRows : reports.Take(1).ToList();
        }
        var standardMinutes = await _periods.StandardWorkdayMinutesForAsync(period);
        var result = new List<(string, MemoryStream)>();
        foreach (var report in reports)
        {
            var filled = await FillTemplateAsync(report.Template, new Dictionary<string, object> { ["Title"] = report.Title, ["rows"] = report.Rows });
            var formulas = report.Rows.OfType<FrontlineReportRow>()
                .SelectMany((row, index) => FrontlineSheetFormulas.For(row, FrontlineFirstDataRow + index, standardMinutes)
                    .Select(x => (Cell: x.Key + (FrontlineFirstDataRow + index), Formula: x.Value)))
                .ToDictionary(x => x.Cell, x => x.Formula);
            if (formulas.Count == 0) { result.Add((report.SheetName, filled)); continue; }
            using (filled) result.Add((report.SheetName, XlsxSheetMerger.ApplyFormulas(filled, formulas)));
        }
        return result;
    }

    /// <summary>「迟到早退补卡」工作表的一行，属性名与模板 <c>hr-attendance-anomaly.xlsx</c> 的占位符一一对应。
    /// 数字列是 object：有数写数值，没有写「--」，与 HR 表的写法一致。</summary>
    public sealed class AnomalyReportRow
    {
        public string? Name { get; init; }
        public string? Group { get; init; }
        public object? Total { get; init; }
        public object? LateCount { get; init; }
        public object? LateMinutes { get; init; }
        public object? EarlyLeaveCount { get; init; }
        public object? EarlyLeaveMinutes { get; init; }
        public object? AbsentCount { get; init; }
        public object? AbsentMinutes { get; init; }
        public object? MissingCount { get; init; }
        public object? MakeupCount { get; init; }
        public object? MakeupRequestCount { get; init; }
        public object? UnresolvedMissingCount { get; init; }
        public object? MissingTotal { get; init; }
    }

    public const string NoAnomalyMark = "--";

    /// <summary>异常合计 = 迟到次数 + 早退次数 + 旷工次数 + 缺卡次数；补卡属于假勤，不进合计。
    /// 补卡申请 = 已批的补卡，缺卡未补 = 补卡之后仍缺的卡，缺卡共计 = 两者之和。为 0 的写「--」；
    /// 人工核算的人系统没有算过，整行留空而不是「--」，免得被读成没有异常。</summary>
    /// <param name="absentDayCount">当月有旷工的天数，即旷工次数。</param>
    internal static AnomalyReportRow BuildAnomalyReportRow(string? name, string? group, SummaryFigures figures, int absentDayCount, bool manual)
    {
        object? Count(int value) => manual ? null : value == 0 ? NoAnomalyMark : value;
        var missing = figures.MissingCheckInCount + figures.MissingCheckOutCount;
        return new AnomalyReportRow
        {
            Name = name, Group = group, Total = Count(figures.LateCount + figures.EarlyLeaveCount + absentDayCount + missing),
            LateCount = Count(figures.LateCount), LateMinutes = Count(figures.LateMinutes),
            EarlyLeaveCount = Count(figures.EarlyLeaveCount), EarlyLeaveMinutes = Count(figures.EarlyLeaveMinutes),
            AbsentCount = Count(absentDayCount), AbsentMinutes = Count(figures.AbsentMinutes),
            MissingCount = Count(missing), MakeupCount = Count(figures.MakeupCount),
            MakeupRequestCount = Count(figures.MakeupCount), UnresolvedMissingCount = Count(missing), MissingTotal = Count(figures.MakeupCount + missing)
        };
    }

    public const string AnomalyReportSheetName = "迟到早退补卡";

    /// <summary>按 HR 迟到早退补卡统计表的版式出一张表，全员都列、行序与「月薪考勤统计」一致；缺卡共计之后的列是 HR 自己核对与判罚的，留空。</summary>
    /// <param name="absentDayCounts">每人当月有旷工的天数。</param>
    private async Task<MemoryStream> WriteAnomalyReportAsync(AttendancePeriod period, IReadOnlyDictionary<Guid, int> absentDayCounts, IReadOnlyCollection<Guid>? employeeIds)
    {
        var summaries = await LoadSummariesAsync(period, employeeIds);
        var employees = await LoadEmployeesAsync(summaries.Select(s => s.EmployeeId));
        var rows = OrderForReading(summaries, employees).Select(s => BuildAnomalyReportRow(
            employees.GetValueOrDefault(s.EmployeeId)?.Name, s.AttendanceGroupName, s.Figures, absentDayCounts.GetValueOrDefault(s.EmployeeId), s.SettlementMode == SettlementMode.Manual)).ToList();
        using var filled = await FillTemplateAsync("hr-attendance-anomaly.xlsx", new Dictionary<string, object> { ["rows"] = rows });
        // 「异常合计」到「缺卡共计」十二列，表头占两行
        return XlsxSheetMerger.NumbersFromText(filled, firstRow: 3, firstColumn: 3, lastColumn: 14);
    }

    private static async Task<MemoryStream> FillTemplateAsync(string templateName, Dictionary<string, object> values)
    {
        using var template = typeof(PeriodExporter).Assembly.GetManifestResourceStream("JcStack.Attendance.Settlement.Templates." + templateName)
            ?? throw new InvalidOperationException($"Export template '{templateName}' is missing from the assembly.");
        using var buffer = new MemoryStream();
        await template.CopyToAsync(buffer);
        var stream = new MemoryStream();
        await MiniExcel.SaveAsByTemplateAsync(stream, buffer.ToArray(), values);
        stream.Position = 0;
        return stream;
    }

    private async Task<List<EmployeePeriodSummary>> LoadSummariesAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds)
    {
        var summaries = await _summaries.GetListByPeriodAsync(period.Id);
        return employeeIds == null ? summaries : summaries.Where(s => employeeIds.Contains(s.EmployeeId)).ToList();
    }

    private async Task<Dictionary<Guid, Employee>> LoadEmployeesAsync(IEnumerable<Guid> ids)
        => (await _employees.GetListByIdsAsync(ids.Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);

    /// <summary>与月报页默认排序一致：部门，再按企微账号。</summary>
    private static List<EmployeePeriodSummary> OrderForReading(IEnumerable<EmployeePeriodSummary> summaries, Dictionary<Guid, Employee> employees)
        => summaries.OrderBy(s => s.DepartmentName, StringComparer.Ordinal)
            .ThenBy(s => WeComAccount(employees.GetValueOrDefault(s.EmployeeId)), StringComparer.Ordinal).ToList();

    /// <summary>分钟换成小时，保留两位小数。请假、外出、出差在各张表里都按小时给，与页面和企微单据同一写法。</summary>
    private static decimal Hours(int minutes) => Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);

    /// <summary>逐日明细的列，与 <see cref="BuildDayRowsAsync"/> 每行的键逐一对应；开了加班统计时多一列，见 <see cref="DayHeadersFor"/>。</summary>
    public static readonly IReadOnlyList<string> DayHeaders = new[]
    {
        "企微账号", "姓名", "部门", "日期", "星期", "日类型", "班次", "最早打卡", "最晚打卡",
        "段1进", "段1出", "段2进", "段2出", "段3进", "段3出", "段4进", "段4出",
        "工时(分钟)", "迟到", "早退", "旷工", "请假(小时)", "外出(小时)", "出差(小时)", "补卡次数", "异常", "警告"
    };

    public static IReadOnlyList<string> DayHeadersFor(bool overtimeShown)
    {
        if (!overtimeShown) return DayHeaders;
        var headers = DayHeaders.ToList();
        headers.Insert(headers.IndexOf("工时(分钟)") + 1, "加班(分钟)");
        return headers;
    }

    public virtual async Task<List<Dictionary<string, object?>>> BuildDayRowsAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
        => (await BuildDayExportAsync(period, employeeIds)).Rows;

    /// <summary>逐日明细的行，连同每人当月有旷工的天数：两者出自同一批日结果，只取一次。</summary>
    private async Task<(List<Dictionary<string, object?>> Rows, Dictionary<Guid, int> AbsentDayCounts)> BuildDayExportAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds)
    {
        var absentDayCounts = new Dictionary<Guid, int>();
        var summaries = await LoadSummariesAsync(period, employeeIds);
        // 人工核算的人没有日结果，逐日明细里不列，否则整月显示「未核算」像漏算
        summaries = summaries.Where(s => s.SettlementMode != SettlementMode.Manual).ToList();
        if (summaries.Count == 0) return (new List<Dictionary<string, object?>>(), absentDayCounts);

        var employees = await LoadEmployeesAsync(summaries.Select(s => s.EmployeeId));
        var lastRun = await _runs.GetLatestOverlappingAsync(period.DateFrom, period.DateTo);

        var ordered = OrderForReading(summaries, employees);
        var daysByEmployee = await _daysBuilder.BuildManyAsync(ordered.Select(s => s.EmployeeId).Distinct().ToList(), period, lastRun, includePunches: true);

        var overtimeShown = await PeriodOvertimeColumn.IsShownAsync(_groups, period);
        var rows = new List<Dictionary<string, object?>>();
        foreach (var s in ordered)
        {
            var e = employees.GetValueOrDefault(s.EmployeeId);
            var days = daysByEmployee.GetValueOrDefault(s.EmployeeId) ?? new List<EmployeePeriodDayDto>();
            absentDayCounts[s.EmployeeId] = days.Count(d => d.AbsentMinutes > 0);
            foreach (var d in days)
            {
                var row = new Dictionary<string, object?>
                {
                    ["企微账号"] = WeComAccount(e), ["姓名"] = e?.Name, ["部门"] = s.DepartmentName,
                    ["日期"] = d.Date.ToString("yyyy-MM-dd"), ["星期"] = WeekdayName(d.Date),
                    ["日类型"] = d.SettlementMode == SettlementMode.PresumedPresent && d.Kind == DayKind.ScheduledWorkday ? "工作日（全勤推定）" : DescribeDayKind(d.Kind),
                    ["班次"] = d.ShiftName
                };
                // 两次卡的人只看这两列；多段班再往后看各段归属。只算窗口内未被纠正作废的卡，一张卡时两列相同
                var punches = d.Punches.Where(p => !p.Voided).ToList();
                row["最早打卡"] = punches.Count > 0 ? ClockText(punches[0].AtLocal, d.Date) : null;
                row["最晚打卡"] = punches.Count > 0 ? ClockText(punches[^1].AtLocal, d.Date) : null;
                for (var i = 0; i < 4; i++)
                {
                    var segment = d.Segments.FirstOrDefault(x => x.Index == i);
                    row[$"段{i + 1}进"] = segment?.CheckInLocal is { } checkIn ? ClockText(checkIn, d.Date) : null;
                    row[$"段{i + 1}出"] = segment?.CheckOutLocal is { } checkOut ? ClockText(checkOut, d.Date) : null;
                }
                row["工时(分钟)"] = d.TotalWorkMinutes;
                if (overtimeShown) row["加班(分钟)"] = d.OvertimeMinutes;
                row["迟到"] = d.LateMinutes; row["早退"] = d.EarlyLeaveMinutes; row["旷工"] = d.AbsentMinutes;
                row["请假(小时)"] = Hours(d.LeaveMinutes); row["外出(小时)"] = Hours(d.OutingMinutes); row["出差(小时)"] = Hours(d.BusinessTripMinutes);
                row["补卡次数"] = d.MakeupCount;
                row["异常"] = d.Calculated ? DescribeDayIssues(d.IssueFlags) : $"未核算({DescribeCalculatedReason(d.CalculatedReason)})";
                row["警告"] = string.Join("/", d.Warnings.Select(DescribeWarning));
                rows.Add(row);
            }
        }
        return (rows, absentDayCounts);
    }

    /// <summary>异常类型的固定显示顺序，与网页异常页的类型列表一致；先后只是显示，不代表轻重。</summary>
    public static readonly IReadOnlyList<AttendanceIssueFlags> IssueTypeOrder = new[]
    {
        AttendanceIssueFlags.Absent, AttendanceIssueFlags.ShiftMismatch, AttendanceIssueFlags.MissingCheckIn, AttendanceIssueFlags.MissingCheckOut, AttendanceIssueFlags.Late, AttendanceIssueFlags.EarlyLeave
    };

    /// <summary>与网页同一套叫法：缺上班卡 / 缺下班卡，而不是月报里的缺进卡 / 缺出卡。</summary>
    public static string IssueTypeName(AttendanceIssueFlags type) => type switch
    {
        AttendanceIssueFlags.Absent => "旷工", AttendanceIssueFlags.MissingCheckIn => "缺上班卡", AttendanceIssueFlags.MissingCheckOut => "缺下班卡",
        AttendanceIssueFlags.Late => "迟到", AttendanceIssueFlags.EarlyLeave => "早退", AttendanceIssueFlags.ShiftMismatch => "班次与打卡不符", _ => type.ToString()
    };

    public static readonly IReadOnlyList<string> IssueDayHeaders = new[]
    {
        "企微账号", "姓名", "部门", "考勤组", "日期", "星期", "班次", "异常类型", "旷工分钟", "迟到分钟", "早退分钟",
        "最早打卡", "最晚打卡", "补卡截止", "补卡状态", "复核状态", "审批中单据"
    };

    private static readonly string[] IssueTypeHeaders = { "类型", "企微账号", "姓名", "部门", "考勤组", "天数", "其中未复核" };


    private const string NoMakeupLimitText = "未设，一直可补";

    /// <summary>审批中单据的类型顺序，与单据页一致。</summary>

    private sealed record IssueExportDay(
        Guid EmployeeId, string? Account, string? Name, string? Department, string? Group, AttendanceDay Day, ReviewKind ReviewKind,
        string? Shift, string? FirstPunch, string? LastPunch, DateTime Deadline, IssueStatus Status, string? Pending);

    /// <summary>异常导出：概况、按类型、逐日明细、说明四张表。<paramref name="query"/> 由异常清单同一段转换代码给出，导出范围与清单一致；
    /// 复核与补卡状态两个筛选也按清单的口径：复核在仓储里按天筛，补卡状态取不进 SQL，取回后现算再筛。</summary>
    /// <param name="filterText">筛选的可读描述，写进概况；null 表示没有筛选。</param>
    public virtual async Task<MemoryStream> WriteIssueXlsxAsync(AttendancePeriod period, IssueQuery query, bool? reviewed, IssueStatus? status, string? filterText)
    {
        var days = await BuildIssueExportDaysAsync(period, query, reviewed, status);
        var freshness = await _freshness.CheckAsync(period);

        // 每页都按固定表头写：没有异常的范围也要有表头，整页空白会被当成导出坏了
        var sheets = new Dictionary<string, object>
        {
            ["概况"] = ToTable(new[] { "项目", "内容", "人数", "天数" }, await BuildIssueOverviewRowsAsync(period, days, freshness, filterText)),
            ["按类型"] = ToTable(IssueTypeHeaders, BuildIssueTypeRows(days)),
            ["逐日明细"] = ToTable(IssueDayHeaders, await BuildIssueDayRowsAsync(days)),
            ["说明"] = ToTable(new[] { "项目", "内容" }, IssueNoteRows.Select(n => new List<object?> { n.Item, n.Text }))
        };

        var stream = new MemoryStream();
        var configuration = new OpenXmlConfiguration { FreezeRowCount = 1, EnableAutoWidth = true, FastMode = true };
        await MiniExcel.SaveAsAsync(stream, sheets, excelType: ExcelType.XLSX, configuration: configuration);
        stream.Position = 0;
        return stream;
    }

    private async Task<List<IssueExportDay>> BuildIssueExportDaysAsync(AttendancePeriod period, IssueQuery query, bool? reviewed, IssueStatus? status)
    {
        var rows = await _days.GetIssuesAsync(query, reviewed, null, 0, int.MaxValue);
        if (rows.Count == 0) return new List<IssueExportDay>();

        var issueDays = rows.Select(r => r.Day).ToList();
        var employeeIds = issueDays.Select(d => d.EmployeeId).Distinct().ToList();
        var employees = await LoadEmployeesAsync(employeeIds);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var from = issueDays.Min(d => d.Date); var to = issueDays.Max(d => d.Date);
        var schedules = (await _schedules.GetListByEmployeesAsync(employeeIds, from, to)).ToDictionary(s => (s.EmployeeId, s.Date));
        var groups = (await _groups.GetListByIdsAsync(issueDays.Where(d => d.AttendanceGroupId.HasValue).Select(d => d.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(g => g.Id);
        var cutoffs = await _cutoffs.BuildAsync(from, to);
        var now = _clock.Now;
        // 班次与最早最晚打卡沿用月报逐日明细的组装：同样剔除被纠正作废的卡，一次批量取齐
        var built = await _daysBuilder.BuildManyAsync(employeeIds, period, await _runs.GetLatestOverlappingAsync(period.DateFrom, period.DateTo), includePunches: true);
        var builtDays = built.SelectMany(kv => kv.Value.Select(d => (kv.Key, d))).ToDictionary(x => (x.Key, x.d.Date), x => x.d);
        var pending = await _pendingKinds.LoadAsync(employeeIds, from, to);

        var result = new List<IssueExportDay>();
        foreach (var row in rows)
        {
            var d = row.Day;
            var group = d.AttendanceGroupId.HasValue ? groups.GetValueOrDefault(d.AttendanceGroupId.Value)?.AsOf(d.Date) : null;
            var (deadline, dayStatus) = IssueStatusResolver.Resolve(d, schedules.GetValueOrDefault((d.EmployeeId, d.Date)), group, cutoffs.CutoffUtcFor(d.Date), now);
            if (status.HasValue && dayStatus != status.Value) continue;

            var e = employees.GetValueOrDefault(d.EmployeeId);
            var dto = builtDays.GetValueOrDefault((d.EmployeeId, d.Date));
            var punches = dto?.Punches.Where(p => !p.Voided).ToList() ?? new List<PeriodDayPunchDto>();
            result.Add(new IssueExportDay(d.EmployeeId, WeComAccount(e), e?.Name, DepartmentName(e, departments), row.AttendanceGroupName, d, row.ReviewKind,
                dto?.ShiftName, punches.Count > 0 ? ClockText(punches[0].AtLocal, d.Date) : null, punches.Count > 0 ? ClockText(punches[^1].AtLocal, d.Date) : null,
                deadline, dayStatus, pending.GetValueOrDefault((d.EmployeeId, d.Date))));
        }
        return result
            .OrderBy(x => x.Department ?? string.Empty, StringComparer.Ordinal).ThenBy(x => x.Account ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(x => x.Name ?? string.Empty, StringComparer.Ordinal).ThenBy(x => x.Day.Date).ToList();
    }

    private async Task<List<List<object?>>> BuildIssueDayRowsAsync(List<IssueExportDay> days)
    {
        var tz = await _tenantTimeZone.GetAsync();
        return days.Select(x => new List<object?>
        {
            x.Account, x.Name, x.Department, x.Group, x.Day.Date.ToString("yyyy-MM-dd"), WeekdayName(x.Day.Date), x.Shift, DescribeIssueTypes(x.Day.Figures.IssueFlags),
            x.Day.Figures.AbsentMinutes, x.Day.Figures.LateMinutes, x.Day.Figures.EarlyLeaveMinutes, x.FirstPunch, x.LastPunch,
            x.Deadline == DateTime.MaxValue ? NoMakeupLimitText : ToLocal(x.Deadline, tz).ToString("yyyy-MM-dd HH:mm"),
            DescribeMakeupStatus(x), DescribeReviewKind(x.ReviewKind), x.Pending
        }).ToList();
    }

    /// <summary>一人一类一行：类型按固定顺序，类型内天数多的在前。考勤组列出这些天所在的全部组，月中换组的人不会被说成只在一个组。</summary>
    private static List<List<object?>> BuildIssueTypeRows(List<IssueExportDay> days)
        => IssueTypeOrder.SelectMany(type => days
                .Where(x => (x.Day.Figures.IssueFlags & type) != AttendanceIssueFlags.None)
                .GroupBy(x => x.EmployeeId)
                .Select(g => (Type: type, First: g.First(), Days: g.Count(), Unreviewed: g.Count(x => x.ReviewKind == ReviewKind.None),
                    Groups: string.Join("、", g.OrderBy(x => x.Day.Date).Select(x => x.Group).Where(n => n != null).Distinct())))
                .OrderByDescending(r => r.Days).ThenBy(r => r.First.Department ?? string.Empty, StringComparer.Ordinal).ThenBy(r => r.First.Account ?? string.Empty, StringComparer.Ordinal))
            .Select(r => new List<object?> { IssueTypeName(r.Type), r.First.Account, r.First.Name, r.First.Department, r.Groups.Length == 0 ? null : r.Groups, r.Days, r.Unreviewed })
            .ToList();

    /// <summary>人数按人去重、天数按天计；口径与按人异常汇总一致：一天命中几类就在几类里各算一次。</summary>
    private async Task<List<List<object?>>> BuildIssueOverviewRowsAsync(AttendancePeriod period, List<IssueExportDay> days, PeriodFreshness freshness, string? filterText)
    {
        var tz = await _tenantTimeZone.GetAsync();
        string Local(DateTime utc) => ToLocal(utc, tz).ToString("yyyy-MM-dd HH:mm");
        List<object?> Count(string item, string category, Func<IssueExportDay, bool> match)
        {
            var hits = days.Where(match).ToList();
            return new List<object?> { item, category, hits.Select(x => x.EmployeeId).Distinct().Count(), hits.Count };
        }

        var lastSync = await _syncRuns.FindLatestSucceededForPeriodAsync(period.Code);
        var rows = new List<List<object?>>
        {
            new() { "周期", $"{period.Code}（{period.DateFrom:yyyy-MM-dd} 至 {period.DateTo:yyyy-MM-dd}）", null, null },
            new() { "封账状态", period.IsClosed && period.ClosedAtUtc.HasValue ? $"已封账（{Local(period.ClosedAtUtc.Value)}）" : "未封账", null, null },
            new() { "筛选", filterText ?? "无，周期内全部异常日", null, null },
            new() { "生成时间", Local(_clock.Now), null, null },
            new() { "数字是否过时", DescribeFreshness(period, freshness, Local), null, null },
            new() { "打卡数据导入到", freshness.PunchDataEnd?.ToString("yyyy-MM-dd") ?? "还没有导入过打卡", null, null },
            new() { "企微全量同步", lastSync == null ? "没有同步过" : $"{Local(lastSync.FinishedAtUtc ?? lastSync.StartedAtUtc)} 覆盖 {lastSync.CoveredEmployees} 人", null, null },
            Count("有异常", "合计", _ => true)
        };
        rows.AddRange(IssueTypeOrder.Select(type => Count(IssueTypeName(type), "异常类型", x => (x.Day.Figures.IssueFlags & type) != AttendanceIssueFlags.None)));
        rows.Add(Count("未复核", "复核进度", x => x.ReviewKind == ReviewKind.None));
        rows.Add(Count("已纠正", "复核进度", x => x.ReviewKind == ReviewKind.Corrected));
        rows.Add(Count("确认无误", "复核进度", x => x.ReviewKind == ReviewKind.Confirmed));
        rows.Add(Count("可补卡", "补卡状态", x => DescribeMakeupStatus(x) == "可补卡"));
        rows.Add(Count("已过期", "补卡状态", x => DescribeMakeupStatus(x) == "已过期"));
        rows.Add(Count("未设时限", "补卡状态", x => DescribeMakeupStatus(x) == "未设时限"));
        return rows;
    }

    private static string DescribeFreshness(AttendancePeriod period, PeriodFreshness freshness, Func<DateTime, string> local)
    {
        if (period.IsClosed) return "否：已封账，数字已定格";
        if (freshness.LastRun == null) return "可能过时：这个周期还没有重算过";
        var reasons = new List<string>();
        if (freshness.ConfigChangedSinceLastRun) reasons.Add("上次重算之后改过考勤配置");
        if (freshness.ImportedSinceLastRun) reasons.Add("上次重算之后有导入或回滚");
        if (freshness.UncalculatedDays > 0) reasons.Add($"还有 {freshness.UncalculatedDays} 个工作日未核算");
        var runAt = freshness.LastRun.CompletedAtUtc ?? freshness.LastRun.StartedAtUtc;
        var runText = runAt.HasValue ? $"最近一次重算 {local(runAt.Value)}" : "最近一次重算还没开始";
        return reasons.Count == 0 ? $"否：{runText} 之后没有新的改动" : $"可能过时：{string.Join("；", reasons)}（{runText}），重算后再导出";
    }

    /// <summary>文件离开系统后会被转发，页面上的提示跟不过去，各列口径写在文件里。</summary>
    private static readonly (string Item, string Text)[] IssueNoteRows =
    {
        ("一天多种异常", "一天可以同时命中多种异常（如迟到又缺下班卡）：逐日明细里同一行列出全部类型，按类型表与概况里各算一次，所以各类型天数相加可能大于有异常的天数"),
        ("类型顺序", "按类型表与概况的类型先后只是固定的显示顺序，不代表轻重"),
        ("部门", "员工现在所属的部门，一人多个部门时用「；」隔开，与异常清单一致；部门筛选同样按现在的部门。系统不保留调部门的历史，月中调过部门的人按现在的部门筛选与显示"),
        ("考勤组", "逐日明细是这一天生效的考勤组；按类型表列出这一类异常那些天所在的全部考勤组"),
        ("最早打卡、最晚打卡", "当天归属窗口内未被作废的全部打卡的最早与最晚一张；只有一张卡时两列相同。「次日」「前日」表示打卡落在相邻日期"),
        ("补卡截止", "当天归属窗口结束加上考勤组的补卡时限，与补卡核算截止取较早者；两者都没设时写「" + NoMakeupLimitText + "」"),
        ("补卡状态", "可补卡：截止时刻还没到；已过期：截止时刻已过；未设时限：一直可补。按「可补卡」筛选时包含未设时限的日子"),
        ("复核状态", "未复核：还没有人工处理；已纠正：有生效中的人工纠正（含豁免）；确认无误：只确认了判定没错。纠正与确认并存时算已纠正"),
        ("审批中单据", "覆盖这一天、还在审批中的请假、外出、出差、补卡单的类型。审批中的单不参与核算，审批通过并重新导入、重算后，这天的判定可能会变"),
        ("数字是否过时", "导出时核算结果可能落后的原因：上次重算之后改过考勤配置、有新的导入或回滚、还有未核算的工作日。看到这些提示时先重算再导出"),
        ("打卡数据导入到", "已导入的打卡数据覆盖到哪一天；之后的日子没有打卡数据，还不会出现在异常里")
    };

    private static string DescribeMakeupStatus(IssueExportDay x)
        => x.Deadline == DateTime.MaxValue ? "未设时限" : x.Status == IssueStatus.Open ? "可补卡" : "已过期";

    private static string DescribeReviewKind(ReviewKind kind) => kind switch
    {
        ReviewKind.Corrected => "已纠正", ReviewKind.Confirmed => "确认无误", _ => "未复核"
    };

    private static string DescribeIssueTypes(AttendanceIssueFlags flags)
        => string.Join("、", IssueTypeOrder.Where(type => (flags & type) != AttendanceIssueFlags.None).Select(IssueTypeName));

    public virtual async Task<(List<string> Headers, List<List<object?>> Rows)> BuildSetupIssueRowsAsync(AttendancePeriod period)
    {
        var headers = new List<string> { "类型", "账号", "工号", "姓名", "部门", "企微规则名快照", "有打卡", "有申请", "问题起", "问题止", "缺失天数", "段数", "错误码", "错误说明", "定位信息", "观测规则名", "当前分配组", "分配来源", "花名册考勤组", "看到的姓名", "暂存行数" };
        var issues = (await _finder.FindAsync(period, null, null)).Items;
        if (issues.Count == 0) return (headers, new List<List<object?>>());

        // UnboundAccountSkipped 报的是企微账号，没有员工 Id
        var employees = (await _employees.GetListByIdsAsync(issues.Where(i => i.EmployeeId.HasValue).Select(i => i.EmployeeId!.Value).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        // 导出文件的表头与是/否本来就是写死的中文，错误说明跟着请求文化走会混出英文
        using (CultureHelper.Use("zh-Hans"))
        {
            var rows = issues.Select(i =>
            {
                var account = i.EmployeeId.HasValue && employees.TryGetValue(i.EmployeeId.Value, out var e)
                    ? e.ExternalIds.FirstOrDefault(x => x.Provider == ExternalIdProvider.WeCom)?.Value : i.WeComAccount;
                return new List<object?>
                {
                    DescribeSetupIssueType(i.Type), account, i.EmployeeNo, i.EmployeeName, i.DepartmentName, i.ExternalGroupName,
                    i.HasPunches ? "是" : "否", i.HasRequests ? "是" : "否", i.GapFrom, i.GapTo, i.MissingDays, i.Segments, i.ErrorCode,
                    // 同时保留原始错误码：文案给 HR 看，码给对照日志排查用
                    i.ErrorCode is null ? null : _localizer[i.ErrorCode].Value, i.Detail, i.RuleName, i.AssignedGroupName, DescribeAssignmentSource(i.AssignedSource), i.RosterGroupName,
                    i.SeenNames.Count > 0 ? string.Join("、", i.SeenNames) : null, i.Type == SetupIssueType.UnboundAccountSkipped ? i.PendingRowCount : (object?)null
                };
            }).ToList();
            return (headers, rows);
        }
    }

    /// <summary>周期内的人工纠正逐条明细，含已作废的：月报要能解释「为什么这天是正常的」。</summary>
    public virtual async Task<(List<string> Headers, List<List<object?>> Rows)> BuildCorrectionRowsAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var headers = new List<string> { "企微账号", "姓名", "日期起", "日期止", "形式", "内容", "理由", "创建人", "创建时间(本地)", "状态", "作废理由", "作废时间(本地)", "附件数" };
        var corrections = await _corrections.GetListInRangeAsync(period.DateFrom, period.DateTo, activeOnly: false);
        if (employeeIds != null) corrections = corrections.Where(c => employeeIds.Contains(c.EmployeeId)).ToList();
        if (corrections.Count == 0) return (headers, new List<List<object?>>());

        var dtos = await _presenter.ToDtosAsync(corrections);
        var employees = await LoadEmployeesAsync(dtos.Select(d => d.EmployeeId));
        var tz = await _tenantTimeZone.GetAsync();

        var rows = dtos
            .OrderBy(d => WeComAccount(employees.GetValueOrDefault(d.EmployeeId)), StringComparer.Ordinal).ThenBy(d => d.DateFrom)
            .Select(d => new List<object?>
            {
                WeComAccount(employees.GetValueOrDefault(d.EmployeeId)), d.EmployeeName, d.DateFrom, d.DateTo, CorrectionPresenter.DescribeKind(d.Kind), d.Detail, d.Reason,
                d.CreatorName ?? d.CreatorId?.ToString(), ToLocal(d.CreationTime, tz),
                d.Status == CorrectionStatus.Revoked ? "已作废" : "生效中", d.RevokedReason, d.RevokedAtUtc.HasValue ? ToLocal(d.RevokedAtUtc.Value, tz) : null,
                d.Attachments.Count
            }).ToList();
        return (headers, rows);
    }

    /// <summary>周期内员工的请假、外出、出差单，含驳回、审批中、已撤销的：HR 核算时要对着单子看哪些计入了、哪些没有。
    /// 「本月计入(天)」按月度汇总同一规则折天（当天班次时长为基数、单日封顶 1 天），只数落在本周期内、且不是班次与打卡不符待处理的部分。</summary>
    public virtual async Task<(List<string> Headers, List<List<object?>> Rows)> BuildRequestRowsAsync(AttendancePeriod period, IReadOnlyCollection<Guid> employeeIds)
    {
        var headers = new List<string> { "企微账号", "姓名", "类型", "假别", "开始", "结束", "申请时长", "状态", "本月计入(天)", "本月计入(小时)", "事由", "审批意见", "提交时间(本地)", "来源", "补单人", "补单时间(本地)", "企微单号" };
        if (employeeIds.Count == 0) return (headers, new List<List<object?>>());

        var ids = employeeIds.ToList();
        var requests = new List<ImportedRequestBase>();
        requests.AddRange(await _leaves.GetListAsync(null, period.DateFrom, period.DateTo, null, ids));
        requests.AddRange(await _outings.GetListAsync(null, period.DateFrom, period.DateTo, null, ids));
        requests.AddRange(await _trips.GetListAsync(null, period.DateFrom, period.DateTo, null, ids));
        if (requests.Count == 0) return (headers, new List<List<object?>>());

        var employees = await LoadEmployeesAsync(requests.Select(r => r.EmployeeId));
        var tz = await _tenantTimeZone.GetAsync();
        var standard = await _periods.StandardWorkdayMinutesForAsync(period);
        var workdays = (await _schedules.GetListByEmployeesAsync(ids, period.DateFrom, period.DateTo))
            .Where(s => s.Kind == DayKind.ScheduledWorkday).GroupBy(s => s.EmployeeId)
            .ToDictionary(g => g.Key, g => (ISet<DateOnly>)g.Select(s => s.Date).ToHashSet());
        var counted = new Dictionary<Guid, decimal>();
        var countedMinutes = new Dictionary<Guid, int>();
        foreach (var day in await _days.GetListByEmployeesAsync(ids, period.DateFrom, period.DateTo))
        {
            if (PeriodSummarizer.IsShiftMismatchPending(day, workdays.GetValueOrDefault(day.EmployeeId) ?? new HashSet<DateOnly>())) continue;
            foreach (var applied in day.AppliedRequests.GroupBy(a => a.RequestId))
            {
                counted[applied.Key] = counted.GetValueOrDefault(applied.Key) + PeriodSummarizer.DayShare(applied.Sum(a => a.EffectiveMinutes), day.Figures.ScheduledMinutes, standard);
                countedMinutes[applied.Key] = countedMinutes.GetValueOrDefault(applied.Key) + applied.Sum(a => a.EffectiveMinutes);
            }
        }

        var creators = await _userNames.ResolveAsync(requests.Where(r => r.CorrectionId.HasValue && r.CreatorId.HasValue).Select(r => r.CreatorId!.Value));
        string Local(DateTime utc) => ToLocal(utc, tz).ToString("yyyy-MM-dd HH:mm");
        static string Part(DateOnly date, DayPart? part) => part switch { DayPart.Morning => $"{date:yyyy-MM-dd} 上午", DayPart.Afternoon => $"{date:yyyy-MM-dd} 下午", _ => date.ToString("yyyy-MM-dd") };

        var rows = requests
            .OrderBy(r => WeComAccount(employees.GetValueOrDefault(r.EmployeeId)), StringComparer.Ordinal).ThenBy(r => r switch { LeaveRequest l => l.DateFrom, OutingRequest o => o.DateFrom, BusinessTripRequest t => t.DateFrom, _ => default })
            .Select(r =>
            {
                var e = employees.GetValueOrDefault(r.EmployeeId);
                var (kind, leaveType, from, to, stated) = r switch
                {
                    LeaveRequest l => ("请假", DescribeLeaveType(l.LeaveType), l.StartUtc.HasValue ? Local(l.StartUtc.Value) : Part(l.DateFrom, l.StartPart), l.EndUtc.HasValue ? Local(l.EndUtc.Value) : Part(l.DateTo, l.EndPart), l.StatedText),
                    OutingRequest o => ("外出", (string?)null, Local(o.StartUtc), Local(o.EndUtc), o.StatedText),
                    BusinessTripRequest t => ("出差", (string?)null, Part(t.DateFrom, t.StartPart), Part(t.DateTo, t.EndPart), t.StatedText),
                    _ => (r.GetType().Name, (string?)null, (string?)null, (string?)null, (string?)null)
                };
                // 未通过的单不参与核算，留空而不是 0：0 读起来像「算过了、没算进去」
                var approved = r.Status == ImportedRequestStatus.Approved;
                object? days = approved ? Math.Round(counted.GetValueOrDefault(r.Id), 2, MidpointRounding.AwayFromZero) : null;
                object? hours = approved ? Hours(countedMinutes.GetValueOrDefault(r.Id)) : null;
                return new List<object?>
                {
                    WeComAccount(e), e?.Name, kind, leaveType, from, to, stated, DescribeRequestStatus(r.Status), days, hours,
                    r.Reason, r.ApprovalComment, r.SubmittedAtUtc.HasValue ? Local(r.SubmittedAtUtc.Value) : null,
                    r.CorrectionId.HasValue ? "HR 补单" : "企微",
                    r.CorrectionId.HasValue && r.CreatorId is { } creator ? creators.GetValueOrDefault(creator) ?? creator.ToString() : null,
                    r.CorrectionId.HasValue ? Local(r.CreationTime) : null, r.CorrectionId.HasValue ? null : r.ExternalRecordId
                };
            }).ToList();
        return (headers, rows);
    }

    /// <param name="scopeText">导出时用的筛选，写进「说明」页；null 表示全部员工。</param>
    /// <param name="personal">个人导出：加「申请记录」页，HR 版式只出本人所在的那一张；整月全员与按部门、考勤组的导出不是。</param>
    public virtual async Task<MemoryStream> WriteXlsxAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null, string? scopeText = null, bool personal = false)
    {
        var (headers, summaryRows) = await BuildSummaryRowsAsync(period, employeeIds);
        var (dayRows, absentDayCounts) = await BuildDayExportAsync(period, employeeIds);
        var (correctionHeaders, correctionRows) = await BuildCorrectionRowsAsync(period, employeeIds);
        // 与月度汇总一样总带加班列；没开统计加班的组的人这一列为空
        var dayHeaders = DayHeadersFor(true);
        var noteRows = await BuildNoteRowsAsync(period, scopeText, summaryRows.Count, personal);

        // 每页都按固定表头写：没有数据的页也要有表头，整页空白会被当成导出坏了
        var sheets = new Dictionary<string, object>
        {
            ["月度汇总"] = ToTable(headers, summaryRows),
            ["逐日明细"] = ToTable(dayHeaders, dayRows.Select(row => dayHeaders.Select(h => row.GetValueOrDefault(h)).ToList()))
        };
        if (personal && employeeIds != null)
        {
            var (requestHeaders, requestRows) = await BuildRequestRowsAsync(period, employeeIds);
            sheets["申请记录"] = ToTable(requestHeaders, requestRows);
        }
        sheets["人工纠正"] = ToTable(correctionHeaders, correctionRows);
        sheets["说明"] = ToTable(new[] { "项目", "内容" }, noteRows.Select(n => new List<object?> { n.Item, n.Text }));

        var stream = new MemoryStream();
        // 冻结表头与账号、姓名两列：汇总表三十多列，横向滚动后仍要看得见是谁
        var configuration = new OpenXmlConfiguration { FreezeRowCount = 1, FreezeColumnCount = 2, EnableAutoWidth = true, FastMode = true };
        await MiniExcel.SaveAsAsync(stream, sheets, excelType: ExcelType.XLSX, configuration: configuration);
        stream.Position = 0;
        // HR 版式的表带合并表头与样式，只能按模板出；出好后并进来，放在最前面，HR 打开就是这几张
        var hrSheets = await WriteHrReportsAsync(period, employeeIds, personal);
        hrSheets.Add((AnomalyReportSheetName, await WriteAnomalyReportAsync(period, absentDayCounts, employeeIds)));
        hrSheets.Add((OvertimePivotSheet.SheetName, OvertimePivotSheet.Write(await BuildOvertimePivotAsync(period, employeeIds))));
        hrSheets.Add((OvertimeRequestSheet.SheetName, OvertimeRequestSheet.Write(await BuildOvertimeRequestRowsAsync(period, employeeIds))));
        var workbook = stream;
        for (var index = 0; index < hrSheets.Count; index++)
        {
            var (sheetName, sheet) = hrSheets[index];
            var merged = XlsxSheetMerger.InsertFirstSheet(workbook, sheet, sheetName, index);
            workbook.Dispose(); sheet.Dispose();
            workbook = merged;
        }
        return workbook;
    }

    /// <summary>属性注入：构造函数已有二十多个参数，子类与测试替身都照着它写。</summary>
    public OvertimeReviewLoader OvertimeReview { get; set; } = null!;

    /// <summary>「加班汇总表」的行：当月计入的加班大于 0 的人，顺序与其他表一致；数取加班核对的结果，与汇总行里的加班同一来源。</summary>
    internal virtual async Task<List<OvertimePivotSheet.Person>> BuildOvertimePivotAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var summaries = await LoadSummariesAsync(period, employeeIds);
        if (summaries.Count == 0) return new List<OvertimePivotSheet.Person>();
        var ids = summaries.Select(s => s.EmployeeId).ToList();
        var employees = await LoadEmployeesAsync(ids);
        var hours = (await OvertimeReview.LoadAsync(ids, period.DateFrom, period.DateTo, await _days.GetOvertimeDaysAsync(period.DateFrom, period.DateTo, ids)))
            .Where(d => d.Verdict.EffectiveMinutes > 0)
            .GroupBy(d => d.EmployeeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<DateOnly, decimal>)g.ToDictionary(d => d.Date, d => Math.Round(d.Verdict.EffectiveMinutes / 60m, 2, MidpointRounding.AwayFromZero)));
        return OrderForReading(summaries, employees).Where(s => s.SettlementMode != SettlementMode.Manual && hours.ContainsKey(s.EmployeeId))
            .Select(s => new OvertimePivotSheet.Person(employees.GetValueOrDefault(s.EmployeeId)?.Name ?? "", hours[s.EmployeeId])).ToList();
    }

    /// <summary>属性注入，理由同 <see cref="OvertimeReview"/>。</summary>
    public OvertimeReviewDtoBuilder OvertimeRows { get; set; } = null!;

    /// <summary>「加班申请明细」的行：与加班明细页同一批天、同一组数；先列有申请的天，再列没有申请的天，各自按人（与其他表同序）再按日期排。人工核算的人不列。</summary>
    internal virtual async Task<List<OvertimeReviewDto>> BuildOvertimeRequestRowsAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var summaries = await LoadSummariesAsync(period, employeeIds);
        if (summaries.Count == 0) return new List<OvertimeReviewDto>();
        var ids = summaries.Select(s => s.EmployeeId).ToList();
        var employees = await LoadEmployeesAsync(ids);
        var order = OrderForReading(summaries, employees).Where(s => s.SettlementMode != SettlementMode.Manual)
            .Select((s, i) => (s.EmployeeId, i)).ToDictionary(x => x.EmployeeId, x => x.i);
        var days = (await OvertimeReview.LoadAsync(ids, period.DateFrom, period.DateTo, await _days.GetOvertimeDaysAsync(period.DateFrom, period.DateTo, ids)))
            .Where(d => order.ContainsKey(d.EmployeeId))
            .OrderBy(d => d.Request == null).ThenBy(d => order[d.EmployeeId]).ThenBy(d => d.Date)
            .Select(d => (d, employees.GetValueOrDefault(d.EmployeeId))).ToList();
        return await OvertimeRows.BuildAsync(days);
    }

    /// <summary>导出文件名带封账状态与导出时刻：封账前的文件也可能被转发，拿到的人要能看出是哪一版。
    /// 单人导出带上企微账号；文件名只留 ASCII，经 BFF 转发的 content-disposition 不做编码。</summary>
    /// <param name="prefix">区分月报与异常导出等不同文件。</param>
    public virtual async Task<string> BuildFileNameAsync(AttendancePeriod period, string extension, string? account = null, string prefix = "attendance")
    {
        var subject = account == null ? "" : new string(account.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-').ToArray());
        var status = period.IsClosed ? "closed" : "draft";
        return $"{prefix}-{period.Code}{(subject.Length > 0 ? "-" + subject : "")}-{status}-{ToLocal(_clock.Now, await _tenantTimeZone.GetAsync()):yyyyMMddHHmm}.{extension}";
    }

    /// <summary>文件自己说明是哪一版、按什么口径算的：导出后会离开系统被转发，页面上的提示跟不过去。</summary>
    private async Task<List<(string Item, string? Text)>> BuildNoteRowsAsync(AttendancePeriod period, string? scopeText, int employeeCount, bool includeRequests)
    {
        var tz = await _tenantTimeZone.GetAsync();
        string Local(DateTime utc) => ToLocal(utc, tz).ToString("yyyy-MM-dd HH:mm");
        var fullAttendance = await _settings.IsTrueAsync(AttendanceSettings.HrReportFullAttendanceByWeekdayQuota);
        var fullHeaderOnly = fullAttendance ? "" : "全勤、";
        var notes = new List<(string Item, string? Text)>
        {
            ("周期", $"{period.Code}（{period.DateFrom:yyyy-MM-dd} 至 {period.DateTo:yyyy-MM-dd}）"),
            ("状态", period.IsClosed && period.ClosedAtUtc.HasValue
                ? $"已封账（{Local(period.ClosedAtUtc.Value)}），数字已定格"
                : "未封账：之后的导入、纠正与重算都会改变数字，以封账后导出的版本为准"),
            ("最近汇总", period.SummarizedAtUtc.HasValue ? Local(period.SummarizedAtUtc.Value) : "未汇总"),
            ("导出时间", Local(_clock.Now)),
            ("导出范围", scopeText ?? "全部员工"),
            ("人数", employeeCount.ToString()),
            ("", null),
            ("口径", "以下是容易与企微月报混淆的列"),
            ("部门、考勤组", "取汇总时的归属；月中换组取覆盖天数最多的组"),
            ("应出勤天", "周期内排班为工作日的天数，加上「法定假期(天)」「调休算出勤(天)」「不在职(天)」与「调班差异(天)」"),
            ("已核算天", "应出勤天里已有核算结果的天数，法定假期不用核算、直接计入；少于应出勤天说明有日子还没算（未到、缺打卡数据）"),
            ("实际出勤天", "已核算的工作日 − 旷工天 − 请假天 − 班次不符待处理天，不含法定假期。不同于企微的「有打卡的天」：请假要扣掉，休息日来上班不计入"),
            ("总出勤天", "实际出勤天 + 法定假期(天) + 调休算出勤(天) + 考勤设置里选为算出勤的假别的请假天；应出勤天 − 总出勤天即缺勤"),
            ("不在职(天)", "月中入职、离职的人，周期内不在职的日子里按本人考勤组规律本该出勤的天数；已计入应出勤天与已核算天，不计出勤，所以落在缺勤里。考勤设置没开「入离职当月应出勤按整月」时为 0，应出勤只算在职期间"),
            ("调班差异(天)", "个人调班后的排班比考勤组标准规律少（正数）或多（负数）出来的上班天数；已加回应出勤天与已核算天，使应出勤等于按本组标准规律的天数，出勤与判罚仍照实际排班。少上的天落在缺勤里。考勤设置没开「应出勤按考勤组标准规律」时为 0"),
            ("调休算出勤(天)", "排班里由人指定为「调休（算出勤）」的天数：这天不上班、不判旷工，计入应出勤天、已核算天与总出勤天，不计入实际出勤天"),
            ("计薪方式", "汇总时员工的计薪方式（来自花名册），每人按它落在四张 HR 版式表中的一张，未标记的人在「" + HrReportSheetName + "」。汇总早于这一项的月份全员都没有计薪方式，都在「" + HrReportSheetName + "」；应出勤(周一至五)、实际出勤(周一至五)、总出勤(周一至五) 三列在这项功能上线前汇总的行（含已封账的月份）为 0，不是结果，重新汇总后才有数"),
            ("应出勤(周一至五)、实际出勤(周一至五)、总出勤(周一至五)", "应出勤天、实际出勤天、总出勤天里日期落在周一至五的部分；排在周六、周日的工作日不在其中"),
            (HrReportSheetName, "计薪方式为月薪或未标记的人。版式与列照 HR 人工核算表，可整块复制出去：司龄假即年假；月缺勤天数 = 应出勤天数 − 总出勤天数（含还没核算、班次不符待处理的天）；验证列 = 实际出勤天数 + 司龄假 + 法定假 + 事假天数 + 旷工天数 + 病假天数 + 婚假天数 + 陪产假天数 + 产假天数 + 丧假天数，与应出勤天数不等时说明有天数没落在这些列里（还没核算、班次不符待处理，或工伤、调休等没有单独成列的假）；月中入职、离职的人（有不在职天）与有调班差异或调休算出勤的人，验证列 = 总出勤天数 + 月缺勤天数；迟到早退（分钟）= 迟到分钟 + 早退分钟；为 0 的天数与次数留空；全勤留空由 HR 判定；公司取花名册里的劳动关系主体，没有时取考勤设置里的花名册根部门；加班时数(H) = 当月加班合计"),
            (GeneralHourlySheetName, "计薪方式为普工计时的人，版式与列照 HR 的普工计时表：实际出勤天数(周一至周五) 是总出勤里日期在周一至五的部分；实际出勤天数(周一至周六) 是总出勤天数；出勤率 = 实际出勤天数(周一至周六) ÷ 应出勤天数(周一至周六)，应出勤为 0 时留空；月缺勤天数(周一至五) = 应出勤天数(周一至周五) − 实际出勤天数(周一至周五)；月缺勤总天数 = 应出勤天数(周一至周六) − 总出勤天数；第一个验证列 = 实际出勤天数(周一至周五) + 月缺勤天数(周一至五)；第二个验证列 = 实际出勤天数(周一至周六) + 事假 + 旷工 + 丧假 + 病假，有不在职天、调班差异或调休算出勤的人改为总出勤天数 + 月缺勤总天数；为 0 的假别天数、旷工、补卡次数、迟到早退留空，月缺勤为 0 或负数照写；职务取员工的职务，其余列与「" + HrReportSheetName + "」同样取法；总加班时数 = 当月加班合计，加班时数(周一至周五晚上) 与 (周六日全天) 按加班日期的星期几分；" + fullHeaderOnly + "备注只出表头，系统不填"),
            (HourlySheetName, "计薪方式为计时的人，版式与列照 HR 的计时表：实际出勤天数(周一至周五) 是实际出勤里日期在周一至五的部分，不含法定假与假别；实际出勤天数(周一至周六) 是总出勤天数；出勤率 = (实际出勤天数(周一至周六) + 司龄假) ÷ 应出勤天数(周一至周六)，应出勤为 0 时留空；月缺勤天数(周一至五) = 应出勤天数(周一至周五) − 实际出勤天数(周一至周五) − 法定假，照 HR 公式减整月的法定假，可能为负；月缺勤总天数 = 应出勤天数(周一至周六) − 总出勤天数；第一个验证列 = 实际出勤天数(周一至周五) + 月缺勤天数(周一至五) + 法定假；第二个验证列 = 实际出勤天数(周一至周六) + 事假 + 旷工 + 丧假 + 病假 + 司龄假，有不在职天、调班差异或调休算出勤的人改为总出勤天数 + 月缺勤总天数；正常出勤工时(H) = (法定假 + 实际出勤天数(周一至周五)) × 考勤设置里的标准工作日时长；为 0 的假别天数、旷工、补卡次数、迟到早退留空，月缺勤为 0 或负数照写；职务取员工的职务，其余列与「" + HrReportSheetName + "」同样取法；总加班时数 = 当月加班合计；" + fullHeaderOnly + "备注只出表头，系统不填"),
            (PieceSheetName, "计薪方式为计件的人，版式与列照 HR 的计件表：实际出勤天数(周一至周五) 与 (周一至周六) 是实际出勤里日期在周一至五的部分与整月的实际出勤天数，不含法定假与假别；出勤率 = (实际出勤天数(周一至周六) + 法定假 + 司龄假) ÷ 应出勤天数(周一至周六)，应出勤为 0 时留空；月缺勤天数(周一至周五) = 应出勤天数(周一至周五) − 实际出勤天数(周一至周五)；月缺勤天数(周一至周六) = 应出勤天数(周一至周六) − 总出勤天数；为 0 的假别天数、旷工、补卡次数、迟到早退留空，月缺勤为 0 或负数照写；职务取员工的职务，其余列与「" + HrReportSheetName + "」同样取法；支援总加班时数与两列支援加班时数填本人当月的全部加班（合计、周一至五、周六日）；四级部门、支援出勤三列、" + fullHeaderOnly + "备注只出表头，系统不填"),
            (AnomalyReportSheetName, "版式照 HR 的迟到早退补卡统计表，全员都列、行序与月度汇总一致：所属规则是考勤组；异常合计 = 迟到次数 + 早退次数 + 旷工次数 + 缺卡次数；旷工次数是当月有旷工的天数，旷工时长是班内净工时里判为旷工的分钟（迟到、早退超过判罚阈值折成的旷工也在内）；缺卡次数 = 缺进卡 + 缺出卡；没有的写「--」，人工核算的人整行留空；补卡申请 = 已批的补卡，缺卡未补 = 补卡之后仍缺的卡（缺进卡 + 缺出卡），缺卡共计 = 两者之和；「扣奖金/元」到「事假/旷工天数」各列由 HR 判定、核对后自己填，系统不填"),
            ("法定假期(天)", "在职期间节假日日历里的法定假天数，当天本来是否上班都算；已含在应出勤天、已核算天与总出勤天里。考勤设置没开「法定假计入出勤」时为 0，这几列也不含法定假"),
            ("没排班有打卡(天)", "休息日、节假日或没有排班却打了卡的天数，与【排班异常】页同一判定，待处理与已核对不改的都算；只是信息，不计入实际出勤。在【排班异常】里排上班的天已计入出勤，不在此列"),
            ("班次不符待处理(天)", "排的班与实际打卡对不上、还没处理的天；这些天的出勤、工时、请假、外出、出差都不计入本表，HR 改排班或确认无误后重算才计入"),
            ("旷工天、请假天、外出天、出差天", "每天按当天班次时长折算、单日最多 1 天后求和；外出、出差视为出勤"),
            ("总工时(小时)", "班段内的净工时，扣午休、不含班前班后。不同于企微的首末卡跨度"),
            ("迟到分钟", "当月迟到累计；超过判罚阈值已折成旷工的那部分只计在旷工里"),
            ("迟到次数、早退次数", "按班段计，一天两段都迟到算 2 次；企微按天计，一天只算 1 次，两边次数可能不同"),
            ("补卡次数", "企微已通过的补卡审批每条计 1 次（按补卡日期），加上 HR 纠正补卡时勾了「记补卡次数」的每条计 1 次；审批中、驳回、撤销的补卡与作废的纠正不计"),
            ("请假时长(小时)", "当月各天核算实际计入的请假分钟合计换成小时，不折天；各假别列仍是天"),
            ("逐日明细的请假、外出、出差(小时)", "当天计入的分钟换成小时，保留两位小数；申请口径按 0.1 小时取整时与企微单据上的小时数一致"),
            ("核算方式为「人工」", "该员工当月不由系统核算，数字列留空而不是 0"),
            ("核算方式为「全勤推定」的行", "工作日不看打卡、推定全勤，请假外出出差照记只统计，不扣实际出勤天"),
            ("最早打卡、最晚打卡", "当天归属窗口内未被作废的全部打卡的最早与最晚一张；只有一张卡时两列相同。「次日」「前日」表示打卡落在相邻日期"),
        };
        if (await LoadLateEarlyPenaltyAsync() is { } penalty)
            notes.Insert(notes.FindIndex(n => n.Item.StartsWith(HrReportSheetName)) + 1,
                ("迟到早退累计折事假", $"四张 HR 版式表（「{HrReportSheetName}」「{GeneralHourlySheetName}」「{HourlySheetName}」「{PieceSheetName}」）里，当月迟到分钟加早退分钟超过 {penalty.ThresholdMinutes} 分钟的人（人工核算的除外），事假天数加 {penalty.Days:0.##} 天{(penalty.SecondThresholdMinutes is { } second ? $"，超过 {second} 分钟改加 {penalty.SecondDays:0.##} 天" : "")}。「{HrReportSheetName}」里实际出勤天数、总出勤天数各减同样的天数（实际出勤不够减时只减到 0），月缺勤天数加同样的天数；三张一线表里折掉的天数加到事假、从实际出勤天数(周一至周六) 里减去（以该列为限，不够减时只减到 0），月缺勤总天数(周一至周六) 相应增加，出勤率、第二个验证列、全勤按减过的数算；周一至五的各列（应出勤、实际出勤、月缺勤、第一个验证列）与正常出勤工时不变。迟到早退（分钟）照写原值。个人页的出勤卡按这几张表算、含这次折算；「月度汇总」不含，所以这些人在月度汇总与这几张表之间会差这几天"));
        if (fullAttendance)
            notes.Insert(notes.FindIndex(n => n.Item == PieceSheetName) + 1,
                ("一线表的全勤", $"三张一线表的「全勤」= 实际出勤天数(周一至周六) ≥ 应出勤天数(周一至周五) 记「是」，否则「否」；人工核算的人与应出勤天数(周一至周五) 为 0 的人留空；「{HrReportSheetName}」的全勤留空"));
        if (await _settings.IsTrueAsync(AttendanceSettings.HrReportMakeupCountIncludesMissingCards))
            notes.Insert(notes.FindIndex(n => n.Item == "补卡次数") + 1,
                ("HR 格式表的补卡次数", $"「{HrReportSheetName}」「{GeneralHourlySheetName}」「{HourlySheetName}」「{PieceSheetName}」的「补卡次数」列 = 已批的补卡次数 + 未补的缺卡次数（缺进卡 + 缺出卡）；「月度汇总」与个人页仍分开列"));
        notes.Insert(notes.FindIndex(n => n.Item == "实际出勤天") + 1,
            ("加班时长(小时)", "开了统计加班的考勤组，按班次加班起算时刻统计、按组配置的精确到与取整方式取整；与实际出勤分开，不重叠。各表的加班取【加班明细】的计入数，见下面「加班取核对结果」一条"));
        var reviews = await OvertimeReview.LoadAsync(null, period.DateFrom, period.DateTo, await _days.GetOvertimeDaysAsync(period.DateFrom, period.DateTo, null));
        var pending = reviews.Count(r => !r.Verdict.Confirmed);
        notes.Insert(notes.FindIndex(n => n.Item == PieceSheetName) + 1,
            ("加班取核对结果", $"各表的加班取【加班明细】里的数：申请与系统一致的天按申请计，不用核对；不一致与没申请的天按 HR 核对的依据取，以系统为准取系统按打卡算的加班，以申请为准取加班申请的时长，也可以手填。还没核对的天先记系统按打卡算的加班。本周期共 {reviews.Count} 行，其中 {pending} 行还没核对。「{OvertimePivotSheet.SheetName}」按人和日期列出这些数，右侧按加班日期的星期几合计。配了周六出勤工时记加班的计薪方式，周六的在岗工时整天记加班、不计入总工时"));
        notes.Insert(notes.FindIndex(n => n.Item == "加班取核对结果") + 1,
            (OvertimeRequestSheet.SheetName, "列照 HR 的加班申请明细，一行一人一天，先列有加班申请的天，再列没有申请、系统按打卡算出加班的天（这些行的申请列为空）；人工核算的人不列。姓名到备注是申请原文；实际加班时长 = 计入月报的加班（与「" + OvertimePivotSheet.SheetName + "」同一个数）；时间差 = 系统按打卡与考勤组加班规则算的加班；最早上班时间、最晚下班时间取当天归属窗口内的首末卡；核对备注写申请与系统是否一致，以及核对状态（无需核对、待核对，或核对的依据与核对人）；两个验证列 = 实际加班时长是否等于申请时长，考勤规则列 = 时间差是否等于申请时长"));
        if (includeRequests)
            notes.Add(("申请记录", "覆盖本周期的请假、外出、出差单，含驳回、审批中、已撤销的。「来源」为 HR 补单的是在系统里人工补的，「补单人」「补单时间」写明谁在什么时候补的；企微来的单这两列为空。「本月计入(天)」「本月计入(小时)」只对已通过的单给数，小时是计入的分钟换成小时、不折天，为 0 说明整张单没有计入，常见原因是落在休息日、与班次无交集或晚于核算截止，逐日明细的「警告」列会写明；落在班次与打卡不符待处理的天也不计入，处理后才计入"));
        return notes;
    }

    private static string? WeComAccount(Employee? e) => e?.ExternalIds.FirstOrDefault(x => x.Provider == ExternalIdProvider.WeCom)?.Value;

    /// <summary>夜班的卡会落在相邻日期，只写时分会让 01:30 看起来比 20:00 早。</summary>
    internal static string ClockText(DateTime local, DateOnly date)
    {
        var day = DateOnly.FromDateTime(local);
        var prefix = day > date ? "次日 " : day < date ? "前日 " : "";
        return prefix + local.ToString("HH:mm");
    }

    internal static DataTable ToTable(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object?>> rows)
    {
        var table = new DataTable();
        foreach (var header in headers) table.Columns.Add(header, typeof(object));
        foreach (var row in rows) table.Rows.Add(row.Select(v => v ?? DBNull.Value).ToArray());
        return table;
    }

    // 部门名以 Department 主数据现查为准，而非 Employee 上可能过期的快照
    private static string? DepartmentName(Employee? e, Dictionary<Guid, Department> departments)
        => e != null ? DepartmentPathText.Join(e, departments) : null;

    private static string DescribeEmployeeStatus(EmployeeStatus status) => status == EmployeeStatus.Left ? "离职" : "在职";

    private static DateTime ToLocal(DateTime utc, TimeZoneInfo tz) => LocalTime.ToLocal(utc, tz);

    internal static string WeekdayName(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => "周一", DayOfWeek.Tuesday => "周二", DayOfWeek.Wednesday => "周三", DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五", DayOfWeek.Saturday => "周六", _ => "周日"
    };

    /// <summary>汇总时的计薪方式快照；未标记的留空，这些人在「月薪考勤统计」。</summary>
    private static string? DescribePayType(PayType? payType) => payType switch
    {
        PayType.Monthly => "月薪", PayType.GeneralHourly => "普工计时", PayType.Hourly => "计时", PayType.Piece => "计件", _ => null
    };

    private static string DescribeSettlementMode(SettlementMode mode) => mode switch
    {
        SettlementMode.Manual => "人工",
        SettlementMode.PresumedPresent => "全勤推定",
        _ => "系统"
    };

    private static string DescribeDayKind(DayKind kind) => kind switch
    {
        DayKind.ScheduledWorkday => "工作日", DayKind.RestDay => "休息日", DayKind.PublicHoliday => "法定假",
        DayKind.CompanyHoliday => "公司假", DayKind.CompensatoryRest => "调休", DayKind.PaidRestDay => "调休（算出勤）", _ => kind.ToString()
    };

    private static string DescribeCalculatedReason(CalculatedReason reason) => reason switch
    {
        CalculatedReason.NotEnded => "排班窗口未结束", CalculatedReason.Closed => "周期已封账",
        CalculatedReason.Failed => "重算失败", CalculatedReason.NotCalculated => "尚未核算",
        CalculatedReason.NoPunchData => "打卡数据未导入到这天", _ => reason.ToString()
    };

    // 逐日表给 HR 直接看，警告不能落成内部代码；文案与个人日历页的 CalcWarning 词条保持同一口径
    private static string DescribeWarning(string code) => code switch
    {
        WarningCodes.NoShift => "工作日未指定班次",
        WarningCodes.UnusedPunches => "有打卡未归入任何段",
        WarningCodes.RequestOutsideShift => "申请时段与班次无交集",
        WarningCodes.PolicyMissing => "缺少假期口径配置",
        WarningCodes.GroupMissing => "考勤组不存在，迟到早退未折算旷工",
        WarningCodes.RequestOverlap => "同类申请时段重叠，重叠部分只计一次",
        WarningCodes.RequestKindOverlap => "外出与出差时段重叠，重叠部分按出差计",
        WarningCodes.MakeupNotApproved => "补卡未通过，同分钟的打卡未计入",
        WarningCodes.OvertimeMakeup => "补卡记为加班打卡，所在组没开统计加班，未计入",
        WarningCodes.CalibrationSuperseded => "打卡被企微管理员校准取代，未计入",
        WarningCodes.MakeupSideMismatch => "补卡类型与时刻不符，按时刻归入上下班",
        WarningCodes.FreeShiftCrossDayLeave => "跨天请假：自由打卡班没有上下班时间，当天请假时长需人工核对",
        WarningCodes.RaisedLeaveDeducted => "请假多计的分钟已从工时扣除",
        WarningCodes.OvertimeStartMissing => "班次没配加班起算时刻，加班未统计",
        WarningCodes.OvertimeTemplateMissing => "非工作日取不到可套用的固定班次，加班未统计",
        WarningCodes.OvertimeUnpaired => "非工作日的打卡配不成对，加班未统计",
        WarningCodes.OvertimePartlyUnpaired => "非工作日有打卡没配成对，加班可能少算",
        WarningCodes.ReversedPunchUnpaired => "有张卡企微记的上 / 下班与它的时刻对不上（如下班时记成了上班），已按时刻算作上下班；结果不对请人工纠正",
        _ => code
    };

    private static string DescribeLeaveType(LeaveType type) => type switch
    {
        LeaveType.Sick => "病假", LeaveType.Annual => "年假", LeaveType.Personal => "事假", LeaveType.Maternity => "产假", LeaveType.Paternity => "陪产假",
        LeaveType.Bereavement => "丧假", LeaveType.Marriage => "婚假", LeaveType.WorkInjury => "工伤", LeaveType.CompensatoryTime => "调休",
        LeaveType.CompanyAnnual => "公司年假", _ => "其他假"
    };

    private static string DescribeRequestStatus(ImportedRequestStatus status) => status switch
    {
        ImportedRequestStatus.Approved => "已通过", ImportedRequestStatus.Rejected => "已驳回",
        ImportedRequestStatus.Pending => "审批中", ImportedRequestStatus.Revoked => "已撤销", _ => status.ToString()
    };

    private static string DescribeSetupIssueType(SetupIssueType type) => type switch
    {
        SetupIssueType.NoAssignment => "无分配", SetupIssueType.UnknownRuleName => "规则未登记对应",
        SetupIssueType.AssignmentGap => "分配断档", SetupIssueType.NoSchedule => "缺排班",
        SetupIssueType.ScheduleBlocked => "排班解析失败", SetupIssueType.ScheduleStale => "排班已过期",
        SetupIssueType.AssignmentRuleMismatch => "企微规则与分配不一致", SetupIssueType.LeftWithoutLeaveDate => "离职无日期",
        SetupIssueType.RuleConflict => "规则冲突", SetupIssueType.RosterGroupUnmatched => "花名册考勤组找不到",
        SetupIssueType.NotInRoster => "不在当月花名册", SetupIssueType.UnboundAccountSkipped => "有暂存行未处理的账号", SetupIssueType.PunchAfterLeave => "离职后仍有打卡",
        SetupIssueType.RosterActiveNotInContacts => "花名册在职，但企微通讯录里没有或没有绑定账号",
        SetupIssueType.ContactNotOnRoster => "企微通讯录里有，但对不上花名册",
        SetupIssueType.IgnoredRuleName => "规则登记为忽略",
        SetupIssueType.LeaveToConfirm => "离职待确认",
        _ => type.ToString()
    };

    private static string? DescribeAssignmentSource(AssignmentSource? source) => source switch
    {
        AssignmentSource.Manual => "手工", AssignmentSource.WeComRule => "企微规则", AssignmentSource.Roster => "花名册", AssignmentSource.TagRule => "标签规则",
        AssignmentSource.DepartmentRule => "部门规则", AssignmentSource.DefaultGroup => "默认组", null => null, _ => source.ToString()
    };

    /// <summary>逐日明细的异常列：班次与打卡不符且仍在待处理的天，数字没有计入月度汇总，要在这一格里说明。</summary>
    private static string DescribeDayIssues(AttendanceIssueFlags flags)
        => flags.HasFlag(AttendanceIssueFlags.ShiftMismatch) ? DescribeIssueFlags(flags) + "（待处理，不计入月度汇总）" : DescribeIssueFlags(flags);

    private static string DescribeIssueFlags(AttendanceIssueFlags flags)
    {
        var parts = new List<string>();
        if (flags.HasFlag(AttendanceIssueFlags.Late)) parts.Add("迟到");
        if (flags.HasFlag(AttendanceIssueFlags.EarlyLeave)) parts.Add("早退");
        if (flags.HasFlag(AttendanceIssueFlags.MissingCheckIn)) parts.Add("缺进卡");
        if (flags.HasFlag(AttendanceIssueFlags.MissingCheckOut)) parts.Add("缺出卡");
        if (flags.HasFlag(AttendanceIssueFlags.Absent)) parts.Add("旷工");
        if (flags.HasFlag(AttendanceIssueFlags.ShiftMismatch)) parts.Add("班次与打卡不符");
        return string.Join("/", parts);
    }
}
