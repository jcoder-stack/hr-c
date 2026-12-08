using System;

namespace JcStack.Attendance.Policy;

[Serializable]
public class HolidayEntryDto
{
    public DateOnly Date { get; set; }
    public HolidayEntryType Type { get; set; }
    public string? Description { get; set; }
    /// <summary>这一条哪儿来的。预填据此决定动不动它：自己补的可以刷新，人工调过的不碰。</summary>
    public HolidayEntrySource Source { get; set; }
}
