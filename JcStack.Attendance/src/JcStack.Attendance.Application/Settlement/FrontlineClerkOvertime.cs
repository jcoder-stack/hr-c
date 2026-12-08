using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Settlement;

/// <summary>文员表这天的加班：折出的分钟，以及与系统加班是否还对不上、没人定过。</summary>
public sealed record ClerkOvertimeDay(int Minutes, bool Mismatch);

/// <summary>加班核对要看的文员加班，取自一线人员对账的同一次比对，两边口径只有一处。同一个工作单元里同一期只比一次。</summary>
public class FrontlineClerkOvertime : ITransientDependency
{
    private readonly IFrontlineReconcileAppService _frontline;
    private readonly IUnitOfWorkManager _unitOfWork;

    public FrontlineClerkOvertime(IFrontlineReconcileAppService frontline, IUnitOfWorkManager unitOfWork)
    {
        _frontline = frontline; _unitOfWork = unitOfWork;
    }

    /// <summary>按人按天；没导入文员表时为空。</summary>
    public virtual async Task<Dictionary<(Guid EmployeeId, DateOnly Date), ClerkOvertimeDay>> LoadAsync(string code)
    {
        var items = _unitOfWork.Current?.Items;
        if (items?.TryGetValue(Key(code), out var cached) == true) return (Dictionary<(Guid, DateOnly), ClerkOvertimeDay>)cached;
        var map = From(await _frontline.GetAsync(code, FrontlineCompareItems.Overtime));
        if (items != null) items[Key(code)] = map;
        return map;
    }

    /// <summary>调用方在同一个工作单元里已比过一次（且勾了加班）时把结果留下，随后的加班核对不再重比。</summary>
    public virtual void Remember(FrontlineReconcileResultDto result)
    {
        if (result.CompareItems.HasFlag(FrontlineCompareItems.Overtime) && _unitOfWork.Current?.Items is { } items) items[Key(result.PeriodCode)] = From(result);
    }

    private static string Key(string code) => $"FrontlineClerkOvertime:{code}";

    public static Dictionary<(Guid EmployeeId, DateOnly Date), ClerkOvertimeDay> From(FrontlineReconcileResultDto result)
    {
        var map = new Dictionary<(Guid, DateOnly), ClerkOvertimeDay>();
        foreach (var person in result.People)
        foreach (var day in person.Days)
        {
            if (day.TheirEffectiveOvertime is not { } hours) continue;
            // 一线对账的选择不定加班，加班由加班核对定（有核对决定的天比对时已不算差异）
            var differs = day.Issues.HasFlag(FrontlineDayIssue.Overtime);
            map[(person.EmployeeId, day.Date)] = new ClerkOvertimeDay((int)Math.Round(hours * 60m), differs);
        }
        return map;
    }
}
