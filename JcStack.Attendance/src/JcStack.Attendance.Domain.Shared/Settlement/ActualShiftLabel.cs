namespace JcStack.Attendance.Settlement;

/// <summary>按实际打卡看这天上的是日班还是夜班：上班卡与配对的下班卡跨了零点即夜班。</summary>
public enum ActualShiftLabel { Day = 0, Night = 1 }
