namespace JcStack.Attendance.Request;

/// <summary>导入的申请在库内的状态。只有 Approved 参与核算，其余三种只作为复核时的上下文。</summary>
public enum ImportedRequestStatus { Approved = 0, Revoked = 1, Pending = 2, Rejected = 3 }
