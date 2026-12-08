using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class DepartmentSheetAppService : AttendanceAppService, IDepartmentSheetAppService
{
    private readonly PeriodManager _manager;
    private readonly IDepartmentSheetRepository _sheets;
    private readonly IDepartmentSheetSourceRepository _sources;
    private readonly ReconcileSnapshotStore _store;
    private readonly FrontlineSystemDays _systemDays;
    private readonly IFrontlineWorkbenchAppService _workbench;
    private readonly IEmployeeRepository _employees;

    public DepartmentSheetAppService(PeriodManager manager, IDepartmentSheetRepository sheets, IDepartmentSheetSourceRepository sources, ReconcileSnapshotStore store,
        FrontlineSystemDays systemDays, IFrontlineWorkbenchAppService workbench, IEmployeeRepository employees)
    {
        _manager = manager; _sheets = sheets; _sources = sources; _store = store; _systemDays = systemDays; _workbench = workbench; _employees = employees;
    }

    public virtual async Task<DepartmentSheetSetupDto> GetSetupAsync(string code)
    {
        var period = await _manager.GetRequiredAsync(code);
        var (sheets, placements, plans) = await LayoutAsync(period);
        return new DepartmentSheetSetupDto
        {
            PeriodCode = period.Code,
            Sheets = sheets.Select(ToDto).ToList(),
            Sources = placements.Select(p => new DepartmentSheetSourceDto
            {
                FileName = p.Table.FileName, SheetName = p.Table.Sheet.SheetName, Title = p.Table.Sheet.Title, People = p.Table.Sheet.People.Count,
                Blocks = p.Table.Sheet.People.Select(x => x.Block).Distinct().Count(),
                DepartmentSheetId = p.Sheet?.Id, BlockTitle = p.BlockTitle, SortOrder = p.SortOrder, Inherited = p.Inherited
            }).ToList(),
            Plans = plans.Select(p => new DepartmentSheetPlanDto { Name = p.Name, Title = p.Title, Merged = p.Merged, Blocks = p.Blocks.Count, People = p.Blocks.Sum(b => b.Names.Count) }).ToList()
        };
    }

    [Authorize(AttendancePermissions.Periods.Export)]
    public virtual async Task<DepartmentSheetDto> CreateAsync(CreateUpdateDepartmentSheetDto input)
    {
        await EnsureNameFreeAsync(input.Name, null);
        var sheet = new DepartmentSheet(GuidGenerator.Create(), CurrentTenant.Id, input.Name, input.Title, input.SortOrder);
        await _sheets.InsertAsync(sheet, autoSave: true);
        return ToDto(sheet);
    }

    [Authorize(AttendancePermissions.Periods.Export)]
    public virtual async Task<DepartmentSheetDto> UpdateAsync(Guid id, CreateUpdateDepartmentSheetDto input)
    {
        var sheet = await _sheets.GetAsync(id);
        await EnsureNameFreeAsync(input.Name, id);
        sheet.Update(input.Name, input.Title, input.SortOrder);
        await _sheets.UpdateAsync(sheet, autoSave: true);
        return ToDto(sheet);
    }

    [Authorize(AttendancePermissions.Periods.Export)]
    public virtual Task DeleteAsync(Guid id) => _sheets.DeleteAsync(id, autoSave: true);

    [Authorize(AttendancePermissions.Periods.Export)]
    public virtual async Task<DepartmentSheetSetupDto> AssignAsync(string code, AssignDepartmentSheetSourcesInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var existing = (await _sources.GetListByPeriodAsync(period.Code)).ToDictionary(s => (s.FileKey, s.SheetName));
        var sheetIds = (await _sheets.GetOrderedListAsync()).Select(s => s.Id).ToHashSet();
        foreach (var item in input.Sources)
        {
            if (item.DepartmentSheetId is { } sheetId && !sheetIds.Contains(sheetId))
                throw new UserFriendlyException("这张部门考勤表已经不存在，刷新后重选");
            var key = (DepartmentSheetSource.KeyOf(item.FileName), item.SheetName);
            if (existing.TryGetValue(key, out var source))
                await _sources.UpdateAsync(source.Assign(item.DepartmentSheetId, item.BlockTitle, item.SortOrder), autoSave: true);
            else
            {
                source = new DepartmentSheetSource(GuidGenerator.Create(), CurrentTenant.Id, period.Code, key.Item1, key.SheetName).Assign(item.DepartmentSheetId, item.BlockTitle, item.SortOrder);
                await _sources.InsertAsync(source, autoSave: true);
                existing[key] = source;
            }
        }
        return await GetSetupAsync(code);
    }

    [Authorize(AttendancePermissions.Periods.Export)]
    public virtual async Task<IRemoteStreamContent> ExportAsync(string code, ExportDepartmentSheetsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var (_, placements, plans) = await LayoutAsync(period);
        if (plans.Count == 0) throw new BusinessException(AttendanceErrorCodes.DepartmentSheetNoClerkSheets);
        if (input.Names.Count > 0) plans = plans.Where(p => input.Names.Contains(p.Name)).ToList();
        if (plans.Count == 0) throw new UserFriendlyException("没有选中要导出的表");

        var month = new DateOnly(period.DateFrom.Year, period.DateFrom.Month, 1);
        var dates = Enumerable.Range(0, period.DateTo.DayNumber - period.DateFrom.DayNumber + 1).Select(period.DateFrom.AddDays).ToList();
        var names = plans.SelectMany(p => p.Blocks).SelectMany(b => b.Names).ToHashSet();
        // 认人与取数都走一线对账的那一套：同一个名字认成同一个人，同一天是同一个数
        var (summaries, clerkMatched, clerkUnmatched) = await _systemDays.MatchAsync(period, FrontlineSystemDays.UsedPeople(await _store.GetFrontlineFilesAsync(period.Code), period));
        var employees = clerkMatched.Where(m => names.Contains(m.Person.Name)).GroupBy(m => m.Person.Name).ToDictionary(g => g.Key, g => g.First().Employee);
        var unmatched = clerkUnmatched.Where(u => names.Contains(u.Person.Name)).ToList();
        var ids = employees.Values.Select(e => e.Id).Distinct().ToList();
        var (days, ours) = await _systemDays.LoadAsync(ids, period.DateFrom, period.DateTo);
        // 以文员为准定过的加班按文员表折出的分钟取，所以把文员表里认出的人原样交给加班核对
        ours = await _systemDays.WithReviewAsync(ids, period.DateFrom, period.DateTo, days, ours, FrontlineSystemDays.ClerkMinutes(clerkMatched, summaries, ours));

        var standardHours = await _manager.StandardWorkdayMinutesForAsync(period) / 60m;
        DepartmentSheetWorkbook.Person PersonOf(string name, IReadOnlyList<string> columns)
        {
            var blank = new Dictionary<DateOnly, DepartmentSheetCell>();
            if (!employees.TryGetValue(name, out var employee))
                return new DepartmentSheetWorkbook.Person(name, blank, blank, new Dictionary<string, decimal>(), "", Blank: true);
            var summary = summaries[employee.Id];
            var mine = ours.GetValueOrDefault(employee.Id) ?? new Dictionary<DateOnly, FrontlineOurDay>();
            var regular = new Dictionary<DateOnly, DepartmentSheetCell>();
            var overtime = new Dictionary<DateOnly, DepartmentSheetCell>();
            var remarks = new List<string>();
            foreach (var date in dates)
            {
                var leaves = LeavesOn(days.GetValueOrDefault((employee.Id, date)));
                var day = DayOf(employee, summary, date, mine.GetValueOrDefault(date), days.ContainsKey((employee.Id, date)), leaves);
                var cell = DepartmentSheetCells.Regular(day, LeaveName);
                if (!cell.IsEmpty) regular[date] = cell;
                var extra = DepartmentSheetCells.Overtime(day, mine.GetValueOrDefault(date)?.OvertimeHours ?? 0m);
                if (!extra.IsEmpty) overtime[date] = extra;
                if (day.State == DepartmentSheetDayState.Employed)
                    remarks.AddRange(leaves.Select(l => $"{date.Month}月{date.Day}日请{LeaveName(l.Type)}{Hours(l.Minutes).ToString("0.#", CultureInfo.InvariantCulture)}小时"));
            }
            var manual = summary.SettlementMode == SettlementMode.Manual;
            return new DepartmentSheetWorkbook.Person(name, regular, overtime, manual ? new Dictionary<string, decimal>() : LeaveHours(summary, columns), manual ? "" : string.Join("；", remarks));
        }

        var sheets = plans.Select(p => new DepartmentSheetWorkbook.Sheet(p.Name, p.Title,
            p.Blocks.Select(b => new DepartmentSheetWorkbook.Block(b.Title, b.Names.Select(n => PersonOf(n, p.Columns)).ToList())).ToList(), p.Columns)).ToList();

        var notes = await NotesAsync(period, input.CompareItems, placements, plans, unmatched, employees, summaries, standardHours);
        var stream = DepartmentSheetWorkbook.Write(sheets, month, standardHours, notes);
        return new RemoteStreamContent(stream, $"department-sheets-{period.Code}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    private static DepartmentSheetDay DayOf(Employee employee, EmployeePeriodSummary summary, DateOnly date, FrontlineOurDay? our, bool calculated, IReadOnlyList<(LeaveType Type, int Minutes)> leaves)
    {
        if (!employee.IsActiveOn(date))
        {
            var state = employee.IsActiveOn(date.AddDays(-1)) ? DepartmentSheetDayState.Left
                : employee.IsActiveOn(date.AddDays(1)) ? DepartmentSheetDayState.NotHiredYet
                : DepartmentSheetDayState.NotEmployed;
            return DepartmentSheetDay.Blank with { State = state };
        }
        if (summary.SettlementMode == SettlementMode.Manual) return DepartmentSheetDay.Blank with { State = DepartmentSheetDayState.Manual };
        if (our == null) return DepartmentSheetDay.Blank;
        // 排了班的工作日还没有日结果：没核算，不能当成 0 让人签字
        var pending = our.Pending || (!calculated && our.Kind == DayKind.ScheduledWorkday);
        return new DepartmentSheetDay(DepartmentSheetDayState.Employed, pending, our.WorkHours, our.Kind == DayKind.PublicHoliday, leaves, our.AbsentMinutes,
            WorkedAsOvertime: our.WholeDayOvertime && our.OvertimeHours > 0);
    }

    private static List<(LeaveType Type, int Minutes)> LeavesOn(AttendanceDay? day)
        => day == null
            ? new List<(LeaveType, int)>()
            : day.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType.HasValue && a.EffectiveMinutes > 0)
                .GroupBy(a => a.LeaveType!.Value).Select(g => (g.Key, g.Sum(a => a.EffectiveMinutes))).ToList();

    /// <summary>合计区各假别列的小时，取汇总行里按假别的请假时长；「其他请假」是表上没有单独成列的各假之和。</summary>
    private static Dictionary<string, decimal> LeaveHours(EmployeePeriodSummary summary, IReadOnlyList<string> columns)
    {
        var shown = new Dictionary<string, LeaveType>
        {
            ["事假"] = LeaveType.Personal, ["病假"] = LeaveType.Sick, ["年假"] = LeaveType.Annual, ["丧假"] = LeaveType.Bereavement, ["调休假"] = LeaveType.CompensatoryTime
        };
        if (columns.Contains(DepartmentSheetColumns.Marriage)) shown[DepartmentSheetColumns.Marriage] = LeaveType.Marriage;
        int Minutes(LeaveType type) => summary.LeaveByType.Where(l => l.LeaveType == type).Sum(l => l.Minutes);
        var hours = shown.ToDictionary(c => c.Key, c => Hours(Minutes(c.Value)));
        if (columns.Contains(DepartmentSheetColumns.OtherLeave))
            hours[DepartmentSheetColumns.OtherLeave] = Hours(summary.LeaveByType.Where(l => !shown.ContainsValue(l.LeaveType)).Sum(l => l.Minutes));
        return hours;
    }

    private async Task<List<(string Item, string Text)>> NotesAsync(AttendancePeriod period, FrontlineCompareItems compareItems, IReadOnlyList<ClerkTablePlacement> placements,
        IReadOnlyList<DepartmentSheetPlan> plans, IReadOnlyList<FrontlineUnmatched> unmatched, IReadOnlyDictionary<string, Employee> employees,
        IReadOnlyDictionary<Guid, EmployeePeriodSummary> summaries, decimal standardHours)
    {
        var standard = standardHours.ToString("0.##", CultureInfo.InvariantCulture);
        var notes = new List<(string, string)>
        {
            ("数据来源", $"表上有谁、分几块、排第几照本周期导入的文员表；格子与合计都是系统 {period.Code} 的数，不取文员表里的数。周期{(period.IsClosed ? "已封账" : "还没封账，数字可能还会变")}"),
            ("格子的写法", "正班格写当天正班工时（小时，一位小数，半天假、部分旷工写剩下的工时）；没有工时的天：法定节假日 ▲，整天事假 ⊙、调休 ◆、年假（司龄假）◎，其他假写假别名称，整天旷工 ○；"
                + $"入职前一天写「{DepartmentSheetCells.NotHiredYet}」、离职后第一天写「{DepartmentSheetCells.Left}」，其余不在职的天留空；还没核算或班次与打卡不符还没处理的天写「{DepartmentSheetCells.Pending}」；人工核算的人整行留空。"
                + "加班格是当天计入月报的加班小时。计薪方式配了周六出勤记加班的人，周六工时在加班行；其余的人在正班行"),
            ("合计的算法", $"出勤天数(周一至五) = 周一至五正班小时合计 ÷ {standard}；出勤天数(周一至六) = 出勤天数(周一至五) + 周六里正班格或加班格有数的天数；"
                + $"月缺勤天数 =（事假 + 病假 + 丧假 小时）÷ {standard}。这是这几张表自己的算法，与按计薪方式的四张月报表按天数算的出勤、缺勤不是一个口径，两边数字可以不同。"
                + "正常出勤总时长是各天格子（一位小数）之和，与月度汇总按分钟合计再取整的数可能差 0.1。"
                + $"加班时长核对取本工作簿「{OvertimePivotSheet.SheetName}」里这个人的总计。各假别小时取月度汇总里按假别的请假时长；备注只列当月生效的请假")
        };

        var workbench = await _workbench.GetAsync(period.Code, compareItems);
        var onSheets = employees.Values.Select(e => e.Id).ToHashSet();
        var pending = workbench.People.Where(p => onSheets.Contains(p.EmployeeId) && p.PendingDays > 0).ToList();
        if (pending.Count > 0)
            notes.Add(("还没处理的差异", $"表上有 {pending.Count} 人、共 {pending.Sum(p => p.PendingDays)} 天与文员表或加班申请的差异还没处理（一线工作台的待处理），这些天照系统的数出"));

        var loose = placements.Where(p => p.Sheet == null).Select(p => $"{p.Table.FileName}·{p.Table.Sheet.SheetName}").ToList();
        if (loose.Count > 0) notes.Add(("没有归并的文员表", "这些文员表没有指定并进哪张部门考勤表，各自成表排在后面：" + string.Join("、", loose)));
        if (unmatched.Count > 0)
            notes.Add(("认不出的人", "文员表上这些名字在本周期有汇总的员工里找不到或有重名，只出了空行：" + string.Join("、", unmatched.Select(u => u.Person.Name).Distinct())));

        var repeated = plans.SelectMany(p => p.Blocks.Select(b => (Sheet: p.Name, b.Names))).SelectMany(b => b.Names.Select(n => (Name: n, b.Sheet)))
            .GroupBy(x => x.Name).Where(g => g.Count() > 1).Select(g => $"{g.Key}（{string.Join("、", g.Select(x => x.Sheet).Distinct())}）").ToList();
        if (repeated.Count > 0) notes.Add(("出现多次的人", string.Join("、", repeated)));

        // 与表上某人同部门、同考勤组却不在任何表上的人：可能是文员漏了
        var covered = onSheets.Select(id => summaries[id]).Where(s => s.DepartmentName != null && s.AttendanceGroupName != null)
            .Select(s => (s.DepartmentName, s.AttendanceGroupName)).ToHashSet();
        var missingIds = summaries.Values.Where(s => !onSheets.Contains(s.EmployeeId) && covered.Contains((s.DepartmentName, s.AttendanceGroupName))).Select(s => s.EmployeeId).ToList();
        if (missingIds.Count > 0)
        {
            var missing = await _employees.GetListByIdsAsync(missingIds, includeDetails: true);
            notes.Add(("不在任何表上的人", "这些人与表上的人同部门、同考勤组，文员表里却没有：" + string.Join("、", missing.OrderBy(e => e.Name, StringComparer.Ordinal)
                .Select(e => $"{e.Name}（{summaries[e.Id].DepartmentName}，{e.FindExternalId(ExternalIdProvider.WeCom) ?? "无企微账号"}）"))));
        }
        return notes;
    }

    private async Task<(List<DepartmentSheet> Sheets, List<ClerkTablePlacement> Placements, List<DepartmentSheetPlan> Plans)> LayoutAsync(AttendancePeriod period)
    {
        var month = new DateOnly(period.DateFrom.Year, period.DateFrom.Month, 1);
        var sheets = await _sheets.GetOrderedListAsync();
        var tables = DepartmentSheetLayout.Tables(await _store.GetFrontlineFilesAsync(period.Code), month);
        var placements = DepartmentSheetLayout.Place(tables, period.Code, await _sources.GetListUpToAsync(period.Code), sheets);
        return (sheets, placements, DepartmentSheetLayout.Plan(placements, $"{month.Year}年{month.Month}月"));
    }

    private async Task EnsureNameFreeAsync(string name, Guid? selfId)
    {
        var same = await _sheets.FindByNameAsync(name.Trim());
        if (same != null && same.Id != selfId) throw new BusinessException(AttendanceErrorCodes.DepartmentSheetNameDuplicate).WithData("Name", name.Trim());
    }

    private static decimal Hours(int minutes) => FrontlineComparer.Round(minutes / 60m);

    private static DepartmentSheetDto ToDto(DepartmentSheet sheet) => new() { Id = sheet.Id, Name = sheet.Name, Title = sheet.Title, SortOrder = sheet.SortOrder };

    private static string LeaveName(LeaveType type) => type switch
    {
        LeaveType.Sick => "病假", LeaveType.Annual => "年假", LeaveType.Personal => "事假", LeaveType.Maternity => "产假", LeaveType.Paternity => "陪产假",
        LeaveType.Bereavement => "丧假", LeaveType.Marriage => "婚假", LeaveType.WorkInjury => "工伤假", LeaveType.CompensatoryTime => "调休",
        LeaveType.CompanyAnnual => "公司年假", _ => "其他假"
    };
}
