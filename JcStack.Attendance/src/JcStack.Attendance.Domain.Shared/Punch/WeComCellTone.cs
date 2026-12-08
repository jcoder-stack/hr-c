namespace JcStack.Attendance.Punch;

/// <summary>企微导出文件给单元格的颜色含义。</summary>
public enum WeComCellTone
{
    /// <summary>红字：迟到、缺卡、旷工、地点或设备异常等。</summary>
    Danger = 1,
    /// <summary>灰字灰底：休息日、失效卡。</summary>
    Muted = 2
}
