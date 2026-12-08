using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>排班表模板的一行：一个人一段日期，<see cref="GroupText"/> 与 <see cref="ShiftText"/> 恰填一个。</summary>
public sealed record ScheduleRow(int RowNo, string Account, string? Name, DateOnly From, DateOnly To, string? GroupText, string? ShiftText, string? Remark, DateOnly? SwapRestDate = null);

public sealed record ScheduleParseResult(IReadOnlyList<ScheduleRow> Rows, IReadOnlyList<ImportRowError> Errors) : ImportParseResultBase(Errors);
