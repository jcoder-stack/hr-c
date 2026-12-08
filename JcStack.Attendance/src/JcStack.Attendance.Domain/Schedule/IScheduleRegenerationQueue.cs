using System;
using System.Threading.Tasks;

namespace JcStack.Attendance.Schedule;

/// <summary>回答「还有没有排队中的重排作业会动到这段日期」，供封账等定格操作在动手前确认排班已经稳定。</summary>
public interface IScheduleRegenerationQueue
{
    Task<bool> HasPendingOverlappingAsync(DateOnly from, DateOnly to);

    /// <summary>排队里是否已有与 <paramref name="args"/> 完全等价（同租户、同员工集合、同区间）的作业。
    /// 排队表是各实例共享的库表，所以这层去重天然跨实例，和分布式锁各自独立生效。
    /// <paramref name="args"/> 的 TenantId 必须就是当前租户：底层按当前租户扫排队表，传别的租户只会得到 false。</summary>
    Task<bool> HasPendingEquivalentAsync(RegenerateScheduleArgs args);

    /// <summary>当前租户是否还有排队中的规则对账、重排或入离职重排作业。批量导入发起重算前要等它们跑完：
    /// 对账作业给新人建分配却只重排不重算，核算抢在它前面，这批人就按没有分配算掉了。</summary>
    Task<bool> HasPendingAssignmentFollowUpAsync();
}
