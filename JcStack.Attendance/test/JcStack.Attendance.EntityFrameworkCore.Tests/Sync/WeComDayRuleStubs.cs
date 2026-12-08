using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute.Core;

namespace JcStack.Attendance.Sync;

/// <summary>日报接口替身：请求范围内每人每天都有一行，闭区间同真实接口。</summary>
internal static class WeComDayRuleStubs
{
    public static IReadOnlyList<WeComDayRule> EveryDay(CallInfo call)
    {
        var (users, from, to) = (call.ArgAt<IReadOnlyList<string>>(1), call.ArgAt<DateTime>(2), call.ArgAt<DateTime>(3));
        return users.SelectMany(_ => Enumerable.Range(0, (int)(to - from).TotalDays + 1), (user, offset) =>
            new WeComDayRule(user, from.AddDays(offset), "", Array.Empty<WeComShiftSegment>())).ToList();
    }
}
