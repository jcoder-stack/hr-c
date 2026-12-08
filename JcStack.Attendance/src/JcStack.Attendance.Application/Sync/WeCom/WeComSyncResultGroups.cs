using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Sync;

/// <summary>把整周期同步的记录项按 HR 要不要处理分类，并排好处理的先后。</summary>
public static class WeComSyncResultGroups
{
    private static readonly SyncRunItemType[] ToHandleOrder =
    [
        SyncRunItemType.NeedsFileUpload, SyncRunItemType.AccountNotMatched, SyncRunItemType.InferredLeaveChanged, SyncRunItemType.MemberDeleted,
        SyncRunItemType.UnrecognizedApproval, SyncRunItemType.ApprovalNotFound, SyncRunItemType.RecalculationSkipped,
        SyncRunItemType.OtherPeriodNeedsRecalculation, SyncRunItemType.MemberListSuspicious, SyncRunItemType.PunchDayNotInReport
    ];

    /// <summary>已移除的接口卡最先给 HR 看，其余仅供查看的按枚举值排。</summary>
    private static readonly SyncRunItemType[] InformationalFirst = [SyncRunItemType.ApiPunchRemoved];

    public static (List<WeComPeriodSyncGroupDto> ToHandle, List<WeComPeriodSyncGroupDto> Informational) Of(IReadOnlyCollection<SyncRunItem> items)
    {
        var toHandle = ToHandleOrder;
        var informational = items.Select(i => i.Type).Distinct().Where(t => !toHandle.Contains(t))
            .OrderBy(t => InformationalFirst.Contains(t) ? 0 : 1).ThenBy(t => (int)t);
        return (Groups(items, toHandle), Groups(items, informational));
    }

    private static List<WeComPeriodSyncGroupDto> Groups(IReadOnlyCollection<SyncRunItem> items, IEnumerable<SyncRunItemType> order)
        => order.Select(type => new WeComPeriodSyncGroupDto
        {
            Type = type,
            Items = items.Where(i => i.Type == type)
                .Select(i => new WeComPeriodSyncItemDto { EmployeeId = i.EmployeeId, Account = i.WeComAccount, Message = i.Message }).ToList()
        }).Where(g => g.Items.Count > 0).ToList();
}
