using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Settlement;

/// <summary>加班核对的行：系统算出或申请了加班的天，加上文员记了加班而系统没有的天。
/// 加班明细页与一线工作台共用；工作台只数天，不需要打卡、排班这些展示信息。</summary>
public class OvertimeReviewRows : ITransientDependency
{
    private readonly PeriodEmployeeScope _scope;
    private readonly OvertimeReviewLoader _loader;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeRepository _employees;
    private readonly FrontlineClerkOvertime _clerk;

    public OvertimeReviewRows(PeriodEmployeeScope scope, OvertimeReviewLoader loader, IAttendanceDayRepository days, IEmployeeRepository employees, FrontlineClerkOvertime clerk)
    {
        _scope = scope; _loader = loader; _days = days; _employees = employees; _clerk = clerk;
    }

    public sealed record Filter(Guid? DepartmentId = null, bool IncludeSubDepartments = false, PayType? PayType = null, DateOnly? Date = null, string? Keyword = null,
        bool ByEmployee = false, Guid? EmployeeId = null, bool Frontline = false);

    public sealed record Row(OvertimeReviewDay Day, Employee? Employee, ClerkOvertimeDay? Clerk)
    {
        public bool ClerkMismatch => Clerk?.Mismatch == true;
        public bool Pending => !Day.Verdict.Confirmed || ClerkMismatch;
        public bool Agreed => Day.Verdict.Confirmed && Day.Decision == null;
        /// <summary>有人定过的依据；没定或一致免核的天为空。</summary>
        public OvertimeDecisionBasis? Basis => Day.Verdict.Confirmed ? Day.Decision?.Basis : null;
        public OvertimeThreeWay ThreeWay => OvertimeThreeWayClassifier.Classify(Clerk?.Minutes, Day.Request?.StatedMinutes, Day.SystemMinutes);
    }

    public virtual async Task<List<Row>> LoadAsync(AttendancePeriod period, Filter filter)
    {
        var scope = await _scope.ResolveAsync(period, filter.DepartmentId.HasValue ? new[] { filter.DepartmentId.Value } : null, filter.IncludeSubDepartments, null);
        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var byKeyword = await _employees.GetIdsByKeywordAsync(filter.Keyword.Trim());
            scope = scope == null ? byKeyword : scope.Intersect(byKeyword).ToList();
        }
        if (filter.EmployeeId is { } employeeId) scope = scope == null || scope.Contains(employeeId) ? new List<Guid> { employeeId } : new List<Guid>();
        var (from, to) = filter.Date is { } date ? (date, date) : (period.DateFrom, period.DateTo);
        if (from < period.DateFrom || to > period.DateTo || scope is { Count: 0 }) return new List<Row>();

        var clerk = await _clerk.LoadAsync(period.Code);
        var days = await _loader.LoadAsync(scope, from, to, await _days.GetOvertimeDaysAsync(from, to, scope), clerk.ToDictionary(c => c.Key, c => c.Value.Minutes));
        // 文员记了加班、系统既没算出加班也没申请的天，照样要核对
        var listed = days.Select(d => (d.EmployeeId, d.Date)).ToHashSet();
        var inScope = scope?.ToHashSet();
        days.AddRange(clerk.Where(c => c.Value.Mismatch && !listed.Contains(c.Key) && c.Key.Date >= from && c.Key.Date <= to && (inScope == null || inScope.Contains(c.Key.EmployeeId)))
            .Select(c => new OvertimeReviewDay(c.Key.EmployeeId, c.Key.Date, 0, null, null, OvertimeReconciler.Resolve(0, null, null, null))));
        var employees = (await _employees.GetListByIdsAsync(days.Select(d => d.EmployeeId).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        var rows = days.Select(d => new Row(d, employees.GetValueOrDefault(d.EmployeeId), clerk.GetValueOrDefault((d.EmployeeId, d.Date))))
            .Where(r => (filter.PayType == null || r.Employee?.PayType == filter.PayType) && (!filter.Frontline || PayTypes.IsFrontline(r.Employee?.PayType)));
        return (filter.ByEmployee
                ? rows.OrderBy(r => r.Employee?.Name, StringComparer.Ordinal).ThenBy(r => r.Day.EmployeeId).ThenBy(r => r.Day.Date)
                : rows.OrderBy(r => r.Pending ? 0 : 1).ThenBy(r => ComparisonRank(r.Day.Verdict.Comparison))
                    .ThenBy(r => r.Day.Date).ThenBy(r => r.Employee?.Name, StringComparer.Ordinal).ThenBy(r => r.Day.EmployeeId))
            .ToList();
    }

    /// <summary>不一致的排最前，其次没申请的，一致的放最后。</summary>
    private static int ComparisonRank(OvertimeComparison comparison) => comparison switch
    {
        OvertimeComparison.Differs => 0,
        OvertimeComparison.Unrequested => 1,
        _ => 2
    };
}
