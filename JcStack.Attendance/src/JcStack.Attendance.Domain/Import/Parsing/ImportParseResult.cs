using System.Collections.Generic;
using JcStack.Attendance.Punch;

namespace JcStack.Attendance.Import.Parsing;

public abstract record ImportParseResultBase(IReadOnlyList<ImportRowError> Errors);

public sealed record PunchParseResult(IReadOnlyList<PunchRow> Rows, IReadOnlyList<ImportRowError> Errors, IReadOnlyList<PunchSnapshotRow> Snapshots, int? DeclaredUtcOffsetHours, IReadOnlyList<WeComRawRow>? RawRows = null)
    : ImportParseResultBase(Errors);

public sealed record ApprovalParseResult<TRow>(IReadOnlyList<TRow> Rows, IReadOnlyList<ImportRowError> Errors) : ImportParseResultBase(Errors) where TRow : IApprovalRow;
