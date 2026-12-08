using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>企微「在职花名册」导出的一行。</summary>
public sealed record RosterRow(int RowNo, string Account, string Name, string? DepartmentPath, string? Title, DateOnly? HireDate);

public sealed record RosterParseResult(IReadOnlyList<RosterRow> Rows, IReadOnlyList<ImportRowError> Errors) : ImportParseResultBase(Errors);

/// <summary>企微「离职记录」导出的一行；同一账号可能有多条历史记录，取舍交给导入器。</summary>
/// <remarks>离职时部门只有末级部门名，不是完整路径。</remarks>
public sealed record TerminationRow(int RowNo, string Account, DateOnly LeaveDate, string Name, string? DepartmentName, string? Title);

public sealed record TerminationParseResult(IReadOnlyList<TerminationRow> Rows, IReadOnlyList<ImportRowError> Errors) : ImportParseResultBase(Errors);

public enum TagMemberType { Employee, Department }

/// <summary>企微「标签」导出的一个成员 × 标签；一格写了多个标签时同一 RowNo 出多条。Id 对成员是账号，对部门是企微部门 ID。</summary>
public sealed record TagRow(int RowNo, TagMemberType Type, string Id, string TagName);

public sealed record TagParseResult(IReadOnlyList<TagRow> Rows, IReadOnlyList<ImportRowError> Errors) : ImportParseResultBase(Errors);
