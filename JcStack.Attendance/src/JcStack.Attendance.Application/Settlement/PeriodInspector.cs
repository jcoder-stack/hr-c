using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Settlement;

/// <summary>周期巡检：把异常日计数与配置异常扫描跑一遍，结果整体写进快照，供工作台直接读取。</summary>
public class PeriodInspector : ITransientDependency
{
    private readonly IAttendanceDayRepository _days;
    private readonly SetupIssueFinder _finder;
    private readonly IPeriodInspectionRepository _inspections;
    private readonly IGuidGenerator _guids;
    private readonly ICurrentTenant _currentTenant;
    private readonly IClock _clock;

    public PeriodInspector(IAttendanceDayRepository days, SetupIssueFinder finder,
        IPeriodInspectionRepository inspections, IGuidGenerator guids, ICurrentTenant currentTenant, IClock clock)
    {
        _days = days; _finder = finder;
        _inspections = inspections; _guids = guids; _currentTenant = currentTenant; _clock = clock;
    }

    public virtual async Task<PeriodInspection> InspectAsync(AttendancePeriod period)
    {
        var query = new IssueQuery { From = period.DateFrom, To = period.DateTo };
        var issueDays = (int)await _days.GetIssueCountAsync(query, null);
        var issueEmployees = (int)await _days.GetIssueEmployeeCountAsync(query, null);
        var issueTypeCounts = await _days.GetIssueTypeEmployeeCountsAsync(query);
        var scan = await _finder.FindAsync(period, null, null);
        var setupIssueCounts = Enum.GetValues<SetupIssueType>().ToDictionary(t => t, t => scan.Items.Count(i => i.Type == t));

        // 两个宿主同时巡检同一周期时会双双 Find 不到而撞上唯一索引；输的那个整个事务性 UOW 回滚、
        // 由作业框架重试，重试时就走到更新分支了，因此这里不额外加锁
        var inspection = await _inspections.FindByCodeAsync(period.Code);
        var isNew = inspection is null;
        inspection ??= new PeriodInspection(_guids.Create(), _currentTenant.Id, period.Code);
        // 探针跑挂时 ScheduleBlocked / ScheduleStale 两类计数是「没测出来」而不是「没问题」；快照是事实记录不是定论，
        // 所以照样落库并把 ProbeFailed 一起带上，由工作台标注出来，而不是丢弃整次巡检结果
        inspection.Record(_clock.Now, scan.ProbeFailed, issueDays, issueEmployees, issueTypeCounts, setupIssueCounts);
        return isNew ? await _inspections.InsertAsync(inspection) : await _inspections.UpdateAsync(inspection);
    }
}
