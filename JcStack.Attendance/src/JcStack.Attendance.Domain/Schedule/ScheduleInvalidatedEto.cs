using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>排班窗口的来源变了，从今天到地平线末要重排；<see cref="CalendarYear"/> 非空时只重排该年。
/// <see cref="Dates"/> 非空时只重排这些日子，且不设今天下界——过去的排班行同样要跟着改。</summary>
public sealed record ScheduleInvalidatedEto(int? CalendarYear, IReadOnlyList<DateOnly>? Dates = null);
