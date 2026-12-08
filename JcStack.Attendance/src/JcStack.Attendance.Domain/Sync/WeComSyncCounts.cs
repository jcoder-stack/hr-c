namespace JcStack.Attendance.Sync;

/// <summary>一次企微同步的计数，交给 <c>SyncRun.CompleteWeCom</c>。</summary>
/// <param name="MembersMissing">本次新发现不见、且绑定了员工的通讯录账号数。</param>
/// <param name="PunchesStaged">账号未绑定员工而进暂存的打卡行数。</param>
/// <param name="RuleDays">日报规则快照的人天数。</param>
public sealed record WeComSyncCounts(int Members, int MembersMissing, int PunchesCreated, int PunchesStaged, int RuleDays,
    int ApprovalsCreated, int ApprovalsUpdated, int ApprovalsRevoked, int ApprovalsStaged);
