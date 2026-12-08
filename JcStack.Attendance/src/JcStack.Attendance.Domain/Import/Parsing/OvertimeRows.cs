using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>加班申请明细的一行：一个人一天。<paramref name="End"/> 相对加班日期 00:00，结束不晚于开始的按到次日算。</summary>
public sealed record OvertimeRow(int RowNo, string Name, DateOnly Date, TimeSpan Start, TimeSpan End, int StatedMinutes, string? Position, string? Output, string? Remark);

public sealed record OvertimeParseResult(IReadOnlyList<OvertimeRow> Rows, IReadOnlyList<ImportRowError> Errors) : ImportParseResultBase(Errors);
