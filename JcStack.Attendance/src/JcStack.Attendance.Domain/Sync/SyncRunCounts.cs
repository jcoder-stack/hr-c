namespace JcStack.Attendance.Sync;

/// <summary>一次同步各项处理结果的计数，由规划与执行阶段汇总后交给 <c>SyncRun.Complete</c>。</summary>
/// <remarks>Accounts* 是企微账号绑定，UserAccounts* 是员工登录账号。</remarks>
public sealed record SyncRunCounts(
    int DepartmentsCreated, int DepartmentsUpdated, int DepartmentsNotInOa,
    int EmployeesCreated, int EmployeesUpdated, int EmployeesLinked, int EmployeesLeft, int EmployeesUnmatched, int OaPeopleUnmatched,
    int AccountsBound, int AccountsRebound, int AccountConflicts,
    int UserAccountsCreated = 0, int UserAccountsDeactivated = 0, int UserAccountsReactivated = 0);
