using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Import;

public sealed record DirectoryEntry(string Account, string? ExternalGroupName, string? ExternalShiftText);

public sealed record DirectoryLookupResult(IReadOnlyDictionary<string, Guid> EmployeeIdsByAccount, IReadOnlyList<string> UnknownAccounts);
