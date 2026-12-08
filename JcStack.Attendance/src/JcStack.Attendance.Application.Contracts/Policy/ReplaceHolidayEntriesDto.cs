using System;
using System.Collections.Generic;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Policy;

[Serializable]
public class ReplaceHolidayEntriesDto : ExtensibleObject
{
    public List<HolidayEntryDto> Entries { get; set; } = new();
    /// <summary>业务上明确「这天不是节假日」的日期。与「还没填」不同——后者两个集合里都没有。</summary>
    public List<DateOnly> Exclusions { get; set; } = new();

    /// <summary>保存后是否立刻按影响面重算。默认 false：不点确认就不动任何已核算的结果。</summary>
    public bool RecalculateAfterSave { get; set; }
}
