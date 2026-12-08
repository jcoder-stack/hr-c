using System;
using System.Collections.Generic;
using Volo.Abp;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Policy;

public class HolidayEntry : ValueObject
{
    public virtual DateOnly Date { get; private set; }
    public virtual HolidayEntryType Type { get; private set; }
    public virtual string? Description { get; private set; }
    /// <summary>来源。预填按它决定动不动这一条：自己补的可以刷新，人工调过的不碰。</summary>
    public virtual HolidayEntrySource Source { get; private set; }

    protected HolidayEntry() { }

    public HolidayEntry(DateOnly date, HolidayEntryType type, string? description,
        HolidayEntrySource source = HolidayEntrySource.Manual)
    {
        Date = date;
        Type = type;
        Description = Check.Length(description, nameof(description), AttendanceConsts.MaxRemarkLength);
        Source = source;
    }

    protected override IEnumerable<object> GetAtomicValues()
    {
        yield return Date;
        yield return Type;
    }
}
