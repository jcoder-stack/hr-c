using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

/// <summary>一串首尾相连的请假：<paramref name="Cover"/> 是整串的时段，起步只算在最早开始的 <paramref name="AnchorId"/> 上；
/// 其中有一张跨天，整串按天实际计、不起步。</summary>
public sealed record LeaveChain(IntervalSet Cover, Guid AnchorId, bool SpansDays, int MemberCount);

public static class LeaveChains
{
    /// <summary>首尾相连的几张请假算一次请假：员工把一段连续的假拆成几张单提交时，起步看合起来的时长，不是每张各抬一次（用户口径）。
    /// 中间只隔着午休、段间休息、班内休息或班外时间也算相连——隔开它们的不是上班时间。不同假别同样相连。</summary>
    public static Dictionary<Guid, LeaveChain> Build(DayTimeline t, IEnumerable<(LeaveRequest Leave, IntervalSet Cover)> leaves)
    {
        var work = RequestDurations.BaseSet(t, deductLunch: true);
        var result = new Dictionary<Guid, LeaveChain>();
        var members = leaves.Where(x => !x.Cover.IsEmpty).OrderBy(x => x.Cover[0].Start).ToList();
        var i = 0;
        while (i < members.Count)
        {
            var chain = new List<(LeaveRequest Leave, IntervalSet Cover)> { members[i] };
            var end = members[i].Cover[^1].End;
            var j = i + 1;
            for (; j < members.Count; j++)
            {
                var start = members[j].Cover[0].Start;
                if (start > end && !IntervalSet.Of(new UtcInterval(end, start)).Intersect(work).IsEmpty) break;
                chain.Add(members[j]);
                if (members[j].Cover[^1].End > end) end = members[j].Cover[^1].End;
            }
            var value = new LeaveChain(IntervalSet.From(chain.SelectMany(x => x.Cover)), chain[0].Leave.Id, chain.Any(x => CoverageBuilder.SpansDays(t, x.Leave)), chain.Count);
            foreach (var m in chain) result[m.Leave.Id] = value;
            i = j;
        }
        return result;
    }
}
