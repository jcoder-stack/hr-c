namespace JcStack.Attendance.Settlement;

public enum SetupIssueType
{
    NoAssignment = 0,
    /// <summary>企微所属规则在当天的规则对应表里没有登记：这几天不生成企微规则分配，落到下一级来源；按规则段逐日判断，连续的日子成一行。</summary>
    UnknownRuleName = 1,
    AssignmentGap = 2,
    NoSchedule = 3,
    ScheduleBlocked = 4,
    ScheduleStale = 5,
    AssignmentRuleMismatch = 6,

    /// <summary>该员工同时落在多条同档、指向不同考勤组的标签规则或部门规则下（部门规则还须不在同一条上下级线上），
    /// 系统不替业务方择一：这些天不给他新建这一类规则的分配；冲突出现前已有的那条分配保留，直到 HR 处理。</summary>
    RuleConflict = 7,

    /// <summary>状态为离职却没有离职日期：所有日期都判为不在职，重算过去周期会清掉此人的历史排班与日结果；导入离职记录补齐，或在企微补登后重新导入。</summary>
    LeftWithoutLeaveDate = 8,

    /// <summary>该员工在当月花名册上，但这个月里没有一天有来源为花名册的生效分配：花名册写的考勤组名在系统里找不到，或月度分配没跑到他。</summary>
    RosterGroupUnmatched = 9,

    /// <summary>该员工本期在职或有打卡，但当月已导过花名册却不在其上：可能已从花名册除名但系统未同步，或花名册漏了他。</summary>
    NotInRoster = 10,

    /// <summary>企微账号在本期数据日期范围内还有暂存行，但账号仍待处理（未绑定也未忽略）：绑定或忽略后这些行才会重放或清除。</summary>
    UnboundAccountSkipped = 11,

    /// <summary>离职日期（以 HR 花名册为准）之后本期仍有打卡：核对是离职日期录错、员工回岗未办入职，还是打卡账号被他人使用。</summary>
    PunchAfterLeave = 12,

    /// <summary>花名册里本期在职，但企微通讯录里没有他或没有给他绑账号：可能企微账号被误删、账号没绑，或花名册漏了离职登记。仅在该周期做过整期企微同步后才有。</summary>
    RosterActiveNotInContacts = 13,

    /// <summary>企微通讯录里有这个账号，但对不上花名册：没绑任何员工，或绑定的员工在本期已离职。HR 已忽略的账号不报。仅在该周期做过整期企微同步后才有。</summary>
    ContactNotOnRoster = 14,

    /// <summary>企微所属规则在规则对应表里登记为「忽略」：这几天不按它分配考勤组，落到花名册等下一级来源。是 HR 有意的登记，只提示，不算缺口。</summary>
    IgnoredRuleName = 15,

    /// <summary>企微打卡接口查不到账号而推断离职，日期还没由花名册或 HR 确认：到员工页登记离职日期或导入花名册；人还在职就核对企微账号。</summary>
    LeaveToConfirm = 16
}
