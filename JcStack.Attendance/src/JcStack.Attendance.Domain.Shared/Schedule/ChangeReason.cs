namespace JcStack.Attendance.Schedule;

/// <summary>规则对账计划里一条变更的缘由，供预览逐人解释「为什么会变」。</summary>
public enum ChangeReason
{
    Joined = 0,
    GroupChanged = 1,
    ExpiryChanged = 2,
    NoLongerMember = 3,
    Excluded = 4,
    Left = 5,
    /// <summary>规则被删除：它名下今天及以后的分配随之撤销。</summary>
    RuleDeleted = 6,
    ReplacedByThisRule = 7,

    /// <summary>这个人改由另一条同类规则管辖（优先级更高，或同一条上下级线上更具体），或从那天起陷入规则冲突。</summary>
    YieldedToHigherPriority = 8
}
