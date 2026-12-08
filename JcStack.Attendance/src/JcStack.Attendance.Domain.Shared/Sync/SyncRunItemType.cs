namespace JcStack.Attendance.Sync;

/// <summary>同步记录项：8–10、17–19 是只供查看的处理明细（谁被对接、新建、标离职、账号变动），其余是需要 HR 处理的情形。</summary>
public enum SyncRunItemType
{
    /// <summary>系统里的员工在 OA 里找不到对应的人。</summary>
    EmployeeUnmatched = 0,
    /// <summary>OA 里的人在系统里没有对应员工。</summary>
    OaPersonUnmatched = 1,
    /// <summary>同一个企微账号值出现在两条及以上在职的 OA 记录上，无法确定归属，谁也不绑。</summary>
    WeComAccountConflict = 2,
    /// <summary>按 OA 的口径，企微账号从一名员工改绑到了另一名员工。</summary>
    WeComAccountRebound = 3,
    /// <summary>OA 记录缺入职日期，无法建立或更新任职段。</summary>
    MissingHireDate = 4,
    /// <summary>OA 记录指向的部门尚未同步。</summary>
    UnknownDepartment = 6,
    /// <summary>OA 输出里同一个人员 ID 出现两次，或 OA 工号与另一名员工的 EmployeeNo 冲突。</summary>
    DuplicateOaRecord = 7,
    /// <summary>现有员工与 OA 人员对接上了，说明写明按什么对上的。仅供查看。</summary>
    Linked = 8,
    /// <summary>按 OA 在职人员新建了员工。仅供查看。</summary>
    Created = 9,
    /// <summary>员工的 OA 状态在这次同步里变为离职。仅供查看。</summary>
    MarkedLeft = 10,
    /// <summary>OA 为在职，系统里当前任职已结束，且 OA 入职日期晚于该段离职日期：疑似返聘。返聘以花名册为准，同步不开新段，请 HR 在花名册登记。</summary>
    RehireSuspected = 11,
    /// <summary>企微通讯录里已不见此成员：离职当天的打卡可能不全，需要关注。</summary>
    MemberDeleted = 12,
    /// <summary>审批单号在企微按单号查不到详情，需要关注。</summary>
    ApprovalNotFound = 13,
    /// <summary>审批的控件或状态认不出，该单未导入，需要关注。</summary>
    UnrecognizedApproval = 14,
    /// <summary>同步写入了数据，但重算没能发起（如周期已封账或正在重算），需要关注。</summary>
    RecalculationSkipped = 15,
    /// <summary>企微通讯录人数异常减少（如应用可见范围被改窄）：本次没有更新在册记录、没有报成员删除，没有标离职，打卡与审批照常，需要关注。</summary>
    MemberListSuspicious = 16,
    /// <summary>为在册员工新建了登录账号。仅供查看。</summary>
    AccountCreated = 17,
    /// <summary>员工离职，对应账号已停用。仅供查看。</summary>
    AccountDeactivated = 18,
    /// <summary>员工返聘，原账号已重新启用。仅供查看。</summary>
    AccountReactivated = 19,
    /// <summary>员工工号与一个未关联到该员工的已有账号用户名相同：只记冲突，不改那个账号，需要关注。</summary>
    AccountNameTaken = 20,
    /// <summary>在册员工没有工号，无法作为用户名建账号，需要关注。</summary>
    AccountNoEmployeeNo = 21,
    /// <summary>建账号、停用或启用时失败（如初始密码不合密码规则），需要关注。</summary>
    AccountFailed = 22,
    /// <summary>整周期同步里企微打卡接口查不到账号或没绑账号的人：接口查不到他的打卡和假勤，需要 HR 另行上传文件补齐，需要关注。</summary>
    NeedsFileUpload = 23,
    /// <summary>企微成员对不上系统里的员工账号，其打卡与审批未导入，需要关注。</summary>
    AccountNotMatched = 24,
    /// <summary>整周期同步写入的假勤单落在另一个周期：只重算了正在看的周期，那个周期要 HR 去重算。是待办，不算同步出了异常。</summary>
    OtherPeriodNeedsRecalculation = 25,
    /// <summary>整个同步范围内企微日报没有这个人的任何一行，之前同步写入、接口没再返回的卡先保留，需要关注。</summary>
    PunchDayNotInReport = 26,
    /// <summary>接口写入的卡企微已不再返回，或日报没有这一天，已从核算移除。仅供查看。</summary>
    ApiPunchRemoved = 27,
    /// <summary>企微打卡接口查不到账号，按离职处理、日期记发现当天；或接口又查得到，推断的离职已撤销。需要 HR 核对。</summary>
    InferredLeaveChanged = 28
}
