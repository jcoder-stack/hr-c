using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Calculation;

public sealed record FailedDay(Guid EmployeeId, DateOnly Date, string ErrorCode, string Message);
public sealed record EmployeeCalculationResult(int Succeeded, int Failed, int Skipped, int Changed, IReadOnlyList<FailedDay> FailedItems);
