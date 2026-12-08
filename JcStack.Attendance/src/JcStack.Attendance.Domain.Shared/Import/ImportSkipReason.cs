namespace JcStack.Attendance.Import;

/// <summary>某一行没有被导入的原因。导入报告按它归并计数——逐行落库「这个槽位没有卡」是噪音，
/// 但一个不说原因的跳过数同样没法判断该不该担心。</summary>
public enum ImportSkipReason
{
    /// <summary>兜底：知道跳过了，但说不出更具体的原因。</summary>
    Unspecified = 0,
    /// <summary>槽位上没有打卡时刻，企微标为无需打卡——当天该段已有批准的假勤。</summary>
    LeaveNoPunchRequired = 1,
    /// <summary>槽位上没有打卡时刻，且不是无需打卡：人确实没打。系统另行按段判缺卡，不依赖这一列。</summary>
    MissingPunch = 2,
    /// <summary>同人同分钟在文件里出现多次，已合并为一条。</summary>
    DuplicateMinute = 3,
    /// <summary>同人同分钟已有补卡生成的打卡，文件里这一行让位。</summary>
    MakeupAlreadyPresent = 4,
    /// <summary>所属周期已封账，结果已定格。</summary>
    PeriodClosed = 5,
    /// <summary>库内记录比这一行新，本行来自更早的导出。</summary>
    StaleExport = 6,
    /// <summary>与库内现状一致，没有可写的变化。</summary>
    NoChange = 7,
    /// <summary>账号不在员工档案里：员工只由在职花名册建立，先同步花名册再重导本文件即可。</summary>
    AccountNotInRoster = 8,
    /// <summary>企微标签的成员是部门：系统部门由花名册的部门路径建立，没有企微部门 ID 可对应。</summary>
    UnsupportedTagMemberType = 9,
    /// <summary>同一账号同一标签在文件里出现多次，只按第一次出现的那行算。</summary>
    DuplicateInFile = 10,
    /// <summary>文件里的企微标签与仍有生效规则的手工标签同名，本次不接管，这个标签的成员不导入。</summary>
    ManualTagNotAdopted = 11,
    /// <summary>账号还没有绑定到员工：行暂存待绑定清单，绑定后重放。</summary>
    AccountNotBound = 12,
    /// <summary>HR 已把账号标记为忽略：行不暂存、不补入，也不再算作待处理的跳过。</summary>
    AccountIgnored = 13,
    /// <summary>审批覆盖的日期全部早于第一个已导入的 HR 花名册月份：那段时间系统还没用花名册建员工，行不导入、不暂存，也不产生待绑定账号。</summary>
    BeforeRosterStart = 14
}
