using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Content;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class OvertimeReviewAppService : AttendanceAppService, IOvertimeReviewAppService
{
    private readonly PeriodManager _manager;
    private readonly OvertimeReviewRows _rows;
    private readonly OvertimeReviewLoader _loader;
    private readonly OvertimeDecisionManager _decisions;
    private readonly OvertimeReviewDtoBuilder _builder;
    private readonly OvertimeReviewExporter _exporter;
    private readonly FrontlineClerkOvertime _clerk;

    public OvertimeReviewAppService(PeriodManager manager, OvertimeReviewRows rows, OvertimeReviewLoader loader, OvertimeDecisionManager decisions,
        OvertimeReviewDtoBuilder builder, OvertimeReviewExporter exporter, FrontlineClerkOvertime clerk)
    {
        _manager = manager; _rows = rows; _loader = loader; _decisions = decisions; _builder = builder; _exporter = exporter; _clerk = clerk;
    }

    private static bool Matches(OvertimeReviewRows.Row r, bool? confirmed, bool? pending, bool? clerkMismatch, OvertimeComparison? comparison,
        bool? agreed = null, OvertimeThreeWay? threeWay = null, bool? decided = null)
        => (confirmed == null || r.Day.Verdict.Confirmed == confirmed) && (pending == null || r.Pending == pending)
           && (clerkMismatch == null || r.ClerkMismatch == clerkMismatch) && (comparison == null || r.Day.Verdict.Comparison == comparison)
           && (agreed == null || r.Agreed == agreed)
           && (threeWay == null || (r.Pending && r.ThreeWay == threeWay))
           && (decided == null || (r.Basis != null) == decided);

    [DisableEntityChangeTracking]
    public virtual async Task<OvertimeReviewListResultDto> GetListAsync(string code, GetOvertimeReviewsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var rows = await _rows.LoadAsync(period, new OvertimeReviewRows.Filter(input.DepartmentId, input.IncludeSubDepartments, input.PayType, input.Date, input.Filter, input.ByEmployee, input.EmployeeId, input.Frontline));
        var matched = rows.Where(r => Matches(r, input.Confirmed, input.Pending, input.ClerkMismatch, input.Comparison, input.Agreed, input.ThreeWay, input.Decided)).ToList();
        int Pending(OvertimeComparison comparison) => rows.Count(r => !r.Day.Verdict.Confirmed && r.Day.Verdict.Comparison == comparison);
        bool Decided(OvertimeReviewRows.Row r) => r.Day.Verdict.Confirmed && r.Day.Decision != null;
        var people = input.ByEmployee ? matched.GroupBy(r => r.Day.EmployeeId).ToList() : null;
        var page = people != null
            ? people.Skip(input.SkipCount).Take(input.MaxResultCount).SelectMany(g => g).ToList()
            : matched.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
        var items = await ToDtosAsync(page);
        return new OvertimeReviewListResultDto
        {
            TotalCount = people?.Count ?? matched.Count,
            Items = items,
            Groups = people != null ? items.GroupBy(i => i.EmployeeId).Select(ToGroup).ToList() : null,
            PendingDiffersCount = Pending(OvertimeComparison.Differs),
            PendingUnrequestedCount = Pending(OvertimeComparison.Unrequested),
            ConfirmedCount = rows.Count(Decided),
            AgreedCount = rows.Count(r => r.Agreed),
            PendingEmployeeCount = rows.Where(r => r.Pending).Select(r => r.Day.EmployeeId).Distinct().Count(),
            PendingCount = rows.Count(r => r.Pending),
            ClerkMismatchCount = rows.Count(r => r.ClerkMismatch),
            ThreeWayCounts = rows.Where(r => r.Pending).GroupBy(r => r.ThreeWay).OrderBy(g => g.Key)
                .Select(g => new OvertimeThreeWayCountDto { ThreeWay = g.Key, Count = g.Count() }).ToList()
        };
    }

    private static OvertimeReviewGroupDto ToGroup(IGrouping<Guid, OvertimeReviewDto> days) => new()
    {
        EmployeeId = days.Key,
        DayCount = days.Count(),
        RequestedMinutes = days.Sum(d => d.RequestedMinutes ?? 0),
        ClerkMinutes = days.Any(d => d.ClerkMinutes != null) ? days.Sum(d => d.ClerkMinutes ?? 0) : null,
        MeasuredMinutes = days.Sum(d => d.MeasuredMinutes ?? 0),
        SystemMinutes = days.Sum(d => d.SystemMinutes),
        EffectiveMinutes = days.Sum(d => d.EffectiveMinutes),
        PendingCount = days.Count(d => d.Pending),
        OddOneOutCount = days.Count(d => d.Pending && d.ThreeWay is OvertimeThreeWay.RequestDiffers or OvertimeThreeWay.ClerkDiffers or OvertimeThreeWay.SystemDiffers)
    };

    [DisableEntityChangeTracking]
    public virtual async Task<IRemoteStreamContent> ExportAsync(string code, ExportOvertimeReviewsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var rows = (await _rows.LoadAsync(period, new OvertimeReviewRows.Filter(input.DepartmentId, input.IncludeSubDepartments, input.PayType, input.Date, input.Filter, input.ByEmployee, input.EmployeeId, input.Frontline)))
            .Where(r => Matches(r, input.Confirmed, input.Pending, input.ClerkMismatch, input.Comparison, input.Agreed, input.ThreeWay, input.Decided)).ToList();
        var stream = await _exporter.WriteAsync(period, await ToDtosAsync(rows));
        return new RemoteStreamContent(stream, $"overtime-review-{period.Code}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<OvertimeReviewBatchResultDto> ResolveAsync(string code, ResolveOvertimeReviewsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var days = InPeriod(period, input.Days);
        var clerk = input.Basis == OvertimeDecisionBasis.Clerk ? await _clerk.LoadAsync(period.Code) : null;
        var decisions = days.Select(d =>
        {
            if (clerk == null) return new OvertimeDecisionInput(d.EmployeeId, d.Date, input.Basis, input.ManualMinutes);
            if (!clerk.TryGetValue(d, out var day))
                throw new BusinessException(AttendanceErrorCodes.OvertimeDecisionWithoutClerk).WithData("Date", d.Date.ToString("yyyy-MM-dd"));
            return new OvertimeDecisionInput(d.EmployeeId, d.Date, input.Basis, day.Minutes);
        }).ToList();
        await _decisions.DecideAsync(decisions);
        await ResummarizeAsync(period, days.Select(d => d.EmployeeId));
        return new OvertimeReviewBatchResultDto { ResolvedCount = days.Count };
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<OvertimeReviewBatchResultDto> ResolveFilteredAsync(string code, ResolveFilteredOvertimeReviewsInput input)
    {
        // 手填的数是逐天定的，不能一个数套到一批天上
        if (input.Basis == OvertimeDecisionBasis.Manual) throw new BusinessException(AttendanceErrorCodes.OvertimeManualMinutesInvalid);
        var period = await _manager.GetRequiredAsync(code);
        var pending = (await _rows.LoadAsync(period, new OvertimeReviewRows.Filter(input.DepartmentId, input.IncludeSubDepartments, input.PayType, input.Date, input.Filter, EmployeeId: input.EmployeeId, Frontline: input.Frontline)))
            .Where(r => Matches(r, null, true, input.ClerkMismatch, input.Comparison, threeWay: input.ThreeWay)).ToList();
        var eligible = input.Basis switch
        {
            OvertimeDecisionBasis.Application => pending.Where(r => r.Day.Request != null).ToList(),
            OvertimeDecisionBasis.Clerk => pending.Where(r => r.Clerk != null).ToList(),
            _ => pending
        };
        await _decisions.DecideAsync(eligible.Select(r => new OvertimeDecisionInput(r.Day.EmployeeId, r.Day.Date, input.Basis, r.Clerk?.Minutes)).ToList());
        await ResummarizeAsync(period, eligible.Select(r => r.Day.EmployeeId));
        return new OvertimeReviewBatchResultDto { ResolvedCount = eligible.Count, SkippedCount = pending.Count - eligible.Count };
    }

    [Authorize(AttendancePermissions.Corrections.Revoke)]
    public virtual async Task RevokeAsync(string code, RevokeOvertimeReviewsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var days = InPeriod(period, input.Days);
        await _decisions.RevokeAsync(days);
        await ResummarizeAsync(period, days.Select(d => d.EmployeeId));
    }

    private static List<(Guid EmployeeId, DateOnly Date)> InPeriod(AttendancePeriod period, IEnumerable<OvertimeReviewDayKeyDto> days)
    {
        var list = days.Select(d => (d.EmployeeId, d.Date)).Distinct().ToList();
        if (list.Any(d => d.Date < period.DateFrom || d.Date > period.DateTo))
            throw new BusinessException(AttendanceErrorCodes.PeriodNotFound).WithData("Code", period.Code);
        return list;
    }

    /// <summary>核对结果要进月报：改过决定的人各自重算周期汇总。</summary>
    private async Task ResummarizeAsync(AttendancePeriod period, IEnumerable<Guid> employeeIds)
    {
        foreach (var employeeId in employeeIds.Distinct()) await _manager.SummarizeEmployeeAsync(period, employeeId);
    }

    private async Task<List<OvertimeReviewDto>> ToDtosAsync(List<OvertimeReviewRows.Row> page)
    {
        var dtos = await _builder.BuildAsync(page.Select(r => (r.Day, r.Employee)).ToList());
        for (var i = 0; i < page.Count; i++)
        {
            dtos[i].ClerkMinutes = page[i].Clerk?.Minutes;
            dtos[i].ClerkMismatch = page[i].ClerkMismatch;
            dtos[i].Pending = page[i].Pending;
            dtos[i].ThreeWay = page[i].ThreeWay;
        }
        return dtos;
    }
}
