using System;
using System.Collections.Generic;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Policy;

/// <summary>这一天**明确不是**节假日，是业务上定过的，不是还没填。
///
/// 没有它的时候，「排除」与「还没填」在库里都表现为没有条目，于是预填会把前者当成缺失补回来——
/// 2026-06-20（端午当天定为上班日）就是这么被补回去的。
///
/// 它不是一种节假日类型，所以不进 <see cref="HolidayEntryType"/>，也不参与排班：
/// 被排除的日期本来就没有条目，排班看到的和没有这条记录时完全一样。</summary>
public class HolidayExclusion : ValueObject
{
    public virtual DateOnly Date { get; private set; }

    protected HolidayExclusion() { }

    public HolidayExclusion(DateOnly date) => Date = date;

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Date;
    }
}
