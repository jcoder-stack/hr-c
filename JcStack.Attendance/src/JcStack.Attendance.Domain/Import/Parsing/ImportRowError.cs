namespace JcStack.Attendance.Import.Parsing;

public sealed record ImportRowError(int RowNo, string? ExternalRecordId, string? EmployeeExternalId, string Message);
