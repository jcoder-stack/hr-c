namespace JcStack.Attendance.Import;

/// <summary>企微「当前审批状态」。只有 Approved 会入库为生效申请，其余一律不计入核算。
/// Pending（审批中）出现在跨周期的宽窗口导出里：单月导出恰好只含已办结的申请，宽窗口才会带上还没走完流程的。</summary>
public enum WeComApprovalStatus { Approved = 0, Revoked = 1, RevokedAfterApproval = 2, Rejected = 3, Pending = 4 }
