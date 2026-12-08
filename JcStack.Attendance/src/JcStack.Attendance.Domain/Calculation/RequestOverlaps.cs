using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

/// <summary>某天被核算采用的一张申请及其当天覆盖的时段。</summary>
public sealed record RequestCover(Guid RequestId, RequestKind Kind, IntervalSet Cover);

/// <summary>一段重叠：<see cref="DroppedId"/> 这张单在 <see cref="Span"/> 里的分钟不计，这段按 <see cref="CountedId"/> 计。</summary>
public sealed record RequestOverlap(Guid CountedId, Guid DroppedId, UtcInterval Span);

/// <summary>还原核算扣重叠的归属，供展示：重叠部分按 请假 &gt; 出差 &gt; 外出 只计一类；同类重叠按 Id 先进入核算的那张计。
/// 三张互相重叠时，一段时间只归给优先级最高的那张。</summary>
public static class RequestOverlaps
{
    public static IReadOnlyList<RequestOverlap> Resolve(IEnumerable<RequestCover> covers)
    {
        var ordered = covers.OrderByDescending(c => Rank(c.Kind)).ThenBy(c => c.RequestId).ToList();
        var result = new List<RequestOverlap>();
        for (var i = 1; i < ordered.Count; i++)
        {
            var remaining = ordered[i].Cover;
            for (var j = 0; j < i && !remaining.IsEmpty; j++)
            {
                var taken = remaining.Intersect(ordered[j].Cover);
                result.AddRange(taken.Select(span => new RequestOverlap(ordered[j].RequestId, ordered[i].RequestId, span)));
                remaining = remaining.Subtract(taken);
            }
        }
        return result;
    }

    private static int Rank(RequestKind kind) => kind switch
    {
        RequestKind.Leave => 2,
        RequestKind.BusinessTrip => 1,
        _ => 0
    };
}
