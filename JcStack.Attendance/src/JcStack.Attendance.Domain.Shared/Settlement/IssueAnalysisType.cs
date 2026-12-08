namespace JcStack.Attendance.Settlement;

/// <summary>异常分析按这五类分开看；缺上班卡与缺下班卡合成一类缺卡。</summary>
public enum IssueAnalysisType
{
    Absent = 0,
    MissingPunch = 1,
    Late = 2,
    EarlyLeave = 3,
    ShiftMismatch = 4
}
