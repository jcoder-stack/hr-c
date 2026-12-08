namespace JcStack.Attendance.Punch;

/// <summary>个人日历【企微打卡记录】页签的数据来源。</summary>
public enum WeComRecordsSource
{
    /// <summary>已导入的文件原文。</summary>
    File = 0,
    /// <summary>企微接口实时查询，不落库。</summary>
    Live = 1
}
